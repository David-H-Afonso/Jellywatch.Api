using System.Text.Json;
using Jellywatch.Api.Application.Interfaces;
using Jellywatch.Api.Contracts;
using Jellywatch.Api.Configuration;
using Jellywatch.Api.Domain.Entities;
using Jellywatch.Api.Domain.Enums;
using Jellywatch.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Jellywatch.Api.Application.Services;

public sealed class BulkMetadataService(JellywatchDbContext context)
{
    public async Task<BulkMetadataJobDto?> EnsureDailyCycleAsync(DateTimeOffset now, WebPushSettings settings,
        CancellationToken cancellationToken = default)
    {
        if (!settings.MetadataRefreshEnabled) return null;
        var zone = TimeZoneInfo.FindSystemTimeZoneById(settings.MetadataTimeZoneId);
        var local = TimeZoneInfo.ConvertTime(now, zone);
        if (local.Hour < settings.MetadataDailyHour) return null;
        var date = local.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        // Persist the daily marker and the queued job atomically. Missed days are not replayed;
        // starting after 03:00 catches up only today's cycle.
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        if (await context.Set<MetadataDailyCycle>().AnyAsync(cycle => cycle.LocalDate == date, cancellationToken))
            return null;
        var job = await EnqueueAsync(cancellationToken);
        context.Add(new MetadataDailyCycle { LocalDate = date, JobId = job.Id, CreatedAtUtc = now.UtcDateTime });
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return job;
    }

    public async Task<BulkMetadataJobDto> EnqueueAsync(CancellationToken cancellationToken = default)
    {
        var active = await context.Set<BulkMetadataJob>().AsNoTracking()
            .FirstOrDefaultAsync(job => job.ActiveKey == "metadata", cancellationToken);
        if (active is not null)
            return ToDto(active, DeserializeFailures(active.FailureDetailsJson));

        var ids = await context.MediaItems
            .Where(item => !item.SkipBulkMetadataRefresh)
            .OrderBy(item => item.Id)
            .Select(item => item.Id)
            .ToListAsync(cancellationToken);
        var job = new BulkMetadataJob
        {
            MediaItemIdsJson = JsonSerializer.Serialize(ids),
            FailureDetailsJson = "[]",
            Total = ids.Count,
            CreatedAt = DateTime.UtcNow,
            Status = ids.Count == 0 ? "Completed" : "Pending",
            ActiveKey = ids.Count == 0 ? null : "metadata",
            CompletedAt = ids.Count == 0 ? DateTime.UtcNow : null
        };
        context.Add(job);
        try { await context.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateException)
        {
            context.Entry(job).State = EntityState.Detached;
            var concurrent = await context.Set<BulkMetadataJob>().AsNoTracking()
                .FirstOrDefaultAsync(row => row.ActiveKey == "metadata", cancellationToken);
            if (concurrent is null) throw;
            return ToDto(concurrent, DeserializeFailures(concurrent.FailureDetailsJson));
        }
        return ToDto(job, []);
    }

    public async Task<BulkMetadataJobDto?> GetLatestAsync(CancellationToken cancellationToken = default)
    {
        var job = await context.Set<BulkMetadataJob>().AsNoTracking().OrderByDescending(row => row.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (job is null) return null;

        var failures = DeserializeFailures(job.FailureDetailsJson);
        if (job.Failed > failures.Count
            && TryParseLastError(job.LastError, out var failedMediaItemId, out var legacyMessage))
        {
            var lastFailureIsStored = failures.Any(failure =>
                failure.MediaItemId == failedMediaItemId
                && string.Equals(failure.Error, legacyMessage, StringComparison.Ordinal));
            if (!lastFailureIsStored)
            {
                var media = await context.MediaItems
                    .AsNoTracking()
                    .Where(item => item.Id == failedMediaItemId)
                    .Select(item => new BulkMetadataMediaSnapshot(
                        item.Id,
                        item.Title,
                        item.MediaType,
                        item.Series != null ? (int?)item.Series.Id : null,
                        item.Movie != null ? (int?)item.Movie.Id : null))
                    .FirstOrDefaultAsync(cancellationToken);

                failures.Add(new BulkMetadataFailureDto(
                    failedMediaItemId,
                    media?.SeriesId,
                    media?.MovieId,
                    media?.MediaType,
                    media?.Title ?? $"Media {failedMediaItemId}",
                    legacyMessage));
            }
        }

        return ToDto(job, failures);
    }

    public async Task ProcessNextAsync(IMetadataResolutionService metadata, ILogger logger, CancellationToken cancellationToken)
    {
        var job = await context.Set<BulkMetadataJob>().FirstOrDefaultAsync(row => row.ActiveKey == "metadata", cancellationToken);
        if (job is null) return;
        var ids = JsonSerializer.Deserialize<List<int>>(job.MediaItemIdsJson) ?? [];
        if (job.Processed < ids.Count)
        {
            var id = ids[job.Processed];
            job.Status = "Running";
            await context.SaveChangesAsync(cancellationToken);
            var succeeded = false;
            string? error = null;
            BulkMetadataFailureDto? failure = null;
            BulkMetadataMediaSnapshot? media = null;
            try
            {
                media = await context.MediaItems
                    .AsNoTracking()
                    .Where(item => item.Id == id)
                    .Select(item => new BulkMetadataMediaSnapshot(
                        item.Id,
                        item.Title,
                        item.MediaType,
                        item.Series != null ? (int?)item.Series.Id : null,
                        item.Movie != null ? (int?)item.Movie.Id : null))
                    .FirstOrDefaultAsync(cancellationToken);
                if (media is null)
                    throw new KeyNotFoundException("Media item was removed after the refresh was queued.");

                await metadata.RefreshMediaItemAsync(id, refreshImages: false, cancellationToken: cancellationToken);
                succeeded = true;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Bulk metadata refresh failed for media {MediaItemId}", id);
                error = $"Media {id}: {exception.GetBaseException().Message}";
                if (error.Length > 500) error = error[..500];
                var separator = error.IndexOf(": ", StringComparison.Ordinal);
                failure = new BulkMetadataFailureDto(
                    id,
                    media?.SeriesId,
                    media?.MovieId,
                    media?.MediaType,
                    media?.Title ?? $"Media {id}",
                    separator >= 0 ? error[(separator + 2)..] : error);
            }
            // Failed external operations can leave pending EF changes. Discard those before
            // persisting the checkpoint; a restart retries only the current unfinished item.
            context.ChangeTracker.Clear();
            job = await context.Set<BulkMetadataJob>().SingleAsync(row => row.Id == job.Id, cancellationToken);
            job.Processed++;
            if (succeeded) job.Succeeded++;
            else
            {
                job.Failed++;
                job.LastError = error;
                var failures = DeserializeFailures(job.FailureDetailsJson);
                if (failure is not null) failures.Add(failure);
                job.FailureDetailsJson = JsonSerializer.Serialize(failures);
            }
        }
        if (job.Processed >= ids.Count)
        {
            job.Status = job.Failed == 0 ? "Completed" : "CompletedWithErrors";
            job.ActiveKey = null;
            job.CompletedAt = DateTime.UtcNow;
        }
        await context.SaveChangesAsync(cancellationToken);
    }

    private static BulkMetadataJobDto ToDto(BulkMetadataJob job, List<BulkMetadataFailureDto> failures) =>
        new(job.Id, job.Status, job.Total, job.Processed, job.Succeeded, job.Failed, job.LastError, failures);

    private static List<BulkMetadataFailureDto> DeserializeFailures(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<BulkMetadataFailureDto>>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static bool TryParseLastError(string? error, out int mediaItemId, out string message)
    {
        mediaItemId = 0;
        message = error ?? string.Empty;
        if (string.IsNullOrWhiteSpace(error) || !error.StartsWith("Media ", StringComparison.Ordinal))
            return false;

        var separator = error.IndexOf(": ", StringComparison.Ordinal);
        if (separator <= "Media ".Length
            || !int.TryParse(error.AsSpan("Media ".Length, separator - "Media ".Length), out mediaItemId))
            return false;

        message = error[(separator + 2)..];
        return true;
    }

    private sealed record BulkMetadataMediaSnapshot(
        int Id,
        string Title,
        MediaType MediaType,
        int? SeriesId,
        int? MovieId);
}
