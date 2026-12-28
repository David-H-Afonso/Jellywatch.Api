using System.Collections.Concurrent;
using System.Security.Cryptography;
using Jellywatch.Api.Contracts;
using Jellywatch.Api.Domain.Entities;
using Jellywatch.Api.Domain.Enums;
using Jellywatch.Api.Infrastructure.ExternalServices;
using Jellywatch.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Jellywatch.Api.Application.Services;

/// <summary>Compares what Seerr and Radarr hold with the library of a profile. Adding a title stays in the media search endpoint.</summary>
public sealed class LibraryImportService(
    JellywatchDbContext db,
    LibrarySourceClient client,
    IDataProtectionProvider dataProtection,
    IMemoryCache cache)
{
    private const int ParallelDescriptions = 8;
    private readonly IDataProtector _protector = dataProtection.CreateProtector("Jellywatch.LibrarySource.v1");

    public async Task<IReadOnlyList<LibrarySourceDto>> ListAsync(CancellationToken cancellationToken) =>
        await db.LibrarySources.AsNoTracking().OrderBy(source => source.Kind)
            .Select(source => new LibrarySourceDto(source.Kind, source.BaseUrl, source.ConnectedAt))
            .ToListAsync(cancellationToken);

    public async Task<ServiceResult<LibrarySourceDto>> ConnectAsync(string kind, ConnectLibrarySourceDto request, CancellationToken cancellationToken)
    {
        if (!LibrarySourceClient.IsKnown(kind)) return ServiceResult<LibrarySourceDto>.Fail("unknown_source", 404);
        var baseUrl = JellyfinServerPolicy.Normalize(request.BaseUrl);
        if (baseUrl is null) return ServiceResult<LibrarySourceDto>.Fail("invalid_address", 400);
        var apiKey = request.ApiKey?.Trim();
        if (string.IsNullOrEmpty(apiKey)) return ServiceResult<LibrarySourceDto>.Fail("invalid_key", 400);

        try
        {
            await client.CheckAsync(kind, baseUrl, apiKey, cancellationToken);
        }
        catch (LibrarySourceException exception)
        {
            return ServiceResult<LibrarySourceDto>.Fail(exception.Code, 400);
        }

        var source = await db.LibrarySources.FindAsync([kind], cancellationToken);
        if (source is null) db.LibrarySources.Add(source = new LibrarySource { Kind = kind });
        source.BaseUrl = baseUrl;
        source.ProtectedApiKey = _protector.Protect(apiKey);
        source.ConnectedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        return ServiceResult<LibrarySourceDto>.Ok(new LibrarySourceDto(source.Kind, source.BaseUrl, source.ConnectedAt));
    }

    public Task DisconnectAsync(string kind, CancellationToken cancellationToken) =>
        db.LibrarySources.Where(source => source.Kind == kind).ExecuteDeleteAsync(cancellationToken);

    public async Task<ServiceResult<LibraryImportDto>> CompareAsync(int profileId, string language, CancellationToken cancellationToken)
    {
        if (!await db.Profiles.AnyAsync(profile => profile.Id == profileId, cancellationToken))
            return ServiceResult<LibraryImportDto>.Fail("Profile not found", 404);

        var sources = await db.LibrarySources.AsNoTracking().OrderBy(source => source.Kind).ToListAsync(cancellationToken);
        var read = await Task.WhenAll(sources.Select(source => ReadAsync(source, cancellationToken)));
        var found = read.SelectMany(result => result.Titles.Select(title => (result.Kind, Title: title)))
            .GroupBy(entry => (entry.Title.IsMovie, entry.Title.TmdbId)).ToList();

        var known = (await db.MediaItems.AsNoTracking().Where(item => item.TmdbId != null)
                .Select(item => new { item.Id, IsMovie = item.MediaType == MediaType.Movie, TmdbId = item.TmdbId!.Value, item.Title, item.ReleaseDate, item.PosterPath, SeriesId = (int?)item.Series!.Id, MovieId = (int?)item.Movie!.Id })
                .ToListAsync(cancellationToken))
            .ToLookup(item => (item.IsMovie, item.TmdbId));
        var added = await db.ProfileWatchStates.Where(state => state.ProfileId == profileId)
            .Select(state => state.MediaItemId).Distinct().ToHashSetAsync(cancellationToken);
        var blocked = await db.ProfileMediaBlocks.Where(block => block.ProfileId == profileId)
            .Select(block => block.MediaItemId).ToHashSetAsync(cancellationToken);

        var visible = found.Where(group => !known[group.Key].Any(item => blocked.Contains(item.Id))).ToList();
        var unnamed = visible.Where(group => !known[group.Key].Any() && group.All(entry => entry.Title.Title is null))
            .Select(group => group.Key).ToList();
        var described = await DescribeAsync(read.FirstOrDefault(result => result.Kind == LibrarySourceClient.Seerr), unnamed, language, cancellationToken);

        var items = visible.Select(group =>
        {
            // The same title can be stored twice; the copy this profile already has is the one that counts.
            var mine = known[group.Key].OrderByDescending(item => added.Contains(item.Id)).FirstOrDefault();
            var title = group.Select(entry => entry.Title).FirstOrDefault(entry => entry.Title is not null) ?? described.GetValueOrDefault(group.Key);
            return new LibraryImportItemDto(
                group.Key.TmdbId,
                group.Key.IsMovie ? "movie" : "series",
                mine?.Title ?? title?.Title,
                title?.Year ?? (mine?.ReleaseDate is { Length: >= 4 } date && int.TryParse(date[..4], out var year) ? year : null),
                title?.PosterUrl ?? LocalPoster(mine?.PosterPath),
                group.Select(entry => entry.Kind).Distinct().Order().ToList(),
                mine is not null && added.Contains(mine.Id),
                mine?.SeriesId,
                mine?.MovieId);
        }).OrderBy(item => item.Title is null).ThenBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase).ToList();

        return ServiceResult<LibraryImportDto>.Ok(new LibraryImportDto(
            read.Select(result => new LibraryImportSourceStatusDto(result.Kind, result.Titles.Count, result.Error)).ToList(),
            items,
            found.Count - visible.Count));
    }

    private sealed record SourceRead(string Kind, string BaseUrl, string ApiKey, List<LibrarySourceTitle> Titles, string? Error);

    private async Task<SourceRead> ReadAsync(LibrarySource source, CancellationToken cancellationToken)
    {
        string apiKey;
        try
        {
            apiKey = _protector.Unprotect(source.ProtectedApiKey);
        }
        catch (CryptographicException)
        {
            return new SourceRead(source.Kind, source.BaseUrl, string.Empty, [], "reconnect");
        }

        try
        {
            var titles = await client.GetTitlesAsync(source.Kind, source.BaseUrl, apiKey, cancellationToken);
            return new SourceRead(source.Kind, source.BaseUrl, apiKey, titles.DistinctBy(title => (title.IsMovie, title.TmdbId)).ToList(), null);
        }
        catch (LibrarySourceException exception)
        {
            return new SourceRead(source.Kind, source.BaseUrl, apiKey, [], exception.Code);
        }
    }

    private async Task<IReadOnlyDictionary<(bool IsMovie, int TmdbId), LibrarySourceTitle>> DescribeAsync(
        SourceRead? seerr, List<(bool IsMovie, int TmdbId)> titles, string language, CancellationToken cancellationToken)
    {
        var described = new ConcurrentDictionary<(bool, int), LibrarySourceTitle>();
        if (seerr is null || titles.Count == 0) return described;
        await Parallel.ForEachAsync(titles, new ParallelOptions { MaxDegreeOfParallelism = ParallelDescriptions, CancellationToken = cancellationToken }, async (key, token) =>
        {
            var cacheKey = ("library-import", language, key.IsMovie, key.TmdbId);
            if (!cache.TryGetValue(cacheKey, out LibrarySourceTitle? title))
            {
                title = await client.DescribeAsync(seerr.BaseUrl, seerr.ApiKey, key.TmdbId, key.IsMovie, language, token);
                if (title is not null) cache.Set(cacheKey, title, TimeSpan.FromHours(12));
            }
            if (title is not null) described[key] = title;
        });
        return described;
    }

    private static string? LocalPoster(string? path) => path?.StartsWith('/') == true ? $"https://image.tmdb.org/t/p/w185{path}" : null;
}
