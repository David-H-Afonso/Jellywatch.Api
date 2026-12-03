using System.Reflection;
using Jellywatch.Api.Application.Interfaces;
using Jellywatch.Api.Application.Services;
using Jellywatch.Api.Configuration;
using Jellywatch.Api.Domain.Entities;
using Jellywatch.Api.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellywatch.Api.Tests;

public class BulkMetadataServiceTests
{
    [Theory]
    [InlineData("2026-01-15T01:59:00Z", false)]
    [InlineData("2026-01-15T02:00:00Z", true)]
    [InlineData("2026-07-15T00:59:00Z", false)]
    [InlineData("2026-07-15T01:00:00Z", true)]
    public async Task DailyCycleStartsAtThreeMadridAcrossDaylightSaving(string utc, bool due)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new JellywatchDbContext(new DbContextOptionsBuilder<JellywatchDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        var service = new BulkMetadataService(db);
        var result = await service.EnsureDailyCycleAsync(DateTimeOffset.Parse(utc), new WebPushSettings());
        Assert.Equal(due, result is not null);
        Assert.Equal(due ? 1 : 0, await db.Set<MetadataDailyCycle>().CountAsync());
    }

    [Fact]
    public async Task DailyMarkerSurvivesRestartAndReusesAnActiveManualJob()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<JellywatchDbContext>().UseSqlite(connection).Options;
        await using var db = new JellywatchDbContext(options);
        await db.Database.EnsureCreatedAsync();
        db.MediaItems.Add(new MediaItem { Title = "One" });
        await db.SaveChangesAsync();
        var service = new BulkMetadataService(db);
        var manual = await service.EnqueueAsync();
        var now = DateTimeOffset.Parse("2026-10-05T04:00:00Z");
        var settings = new WebPushSettings();
        Assert.Equal(manual.Id, (await service.EnsureDailyCycleAsync(now, settings))!.Id);
        await using var restarted = new JellywatchDbContext(options);
        var nextService = new BulkMetadataService(restarted);
        Assert.Null(await nextService.EnsureDailyCycleAsync(now.AddHours(2), settings));
        await nextService.ProcessNextAsync(DispatchProxy.Create<IMetadataResolutionService, MetadataStub>(), NullLogger.Instance, CancellationToken.None);
        Assert.Null(await nextService.EnsureDailyCycleAsync(now.AddHours(3), settings));
        Assert.NotEqual(manual.Id, (await nextService.EnsureDailyCycleAsync(now.AddDays(1), settings))!.Id);
        Assert.Equal(2, await restarted.Set<BulkMetadataJob>().CountAsync());
    }

    [Fact]
    public async Task DisabledScheduleDoesNotEnqueueButManualRefreshStillWorks()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new JellywatchDbContext(new DbContextOptionsBuilder<JellywatchDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        var service = new BulkMetadataService(db);
        Assert.Null(await service.EnsureDailyCycleAsync(DateTimeOffset.Parse("2026-10-05T12:00:00Z"), new WebPushSettings { MetadataRefreshEnabled = false }));
        Assert.Empty(await db.Set<BulkMetadataJob>().ToListAsync());
        Assert.NotNull(await service.EnqueueAsync());
    }

    [Fact]
    public async Task QueueReturnsImmediatelyDeduplicatesAndResumesProgressAfterFailure()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<JellywatchDbContext>().UseSqlite(connection).Options;
        await using var db = new JellywatchDbContext(options);
        await db.Database.EnsureCreatedAsync();
        db.MediaItems.AddRange(new MediaItem { Title = "One" }, new MediaItem { Title = "Two" });
        await db.SaveChangesAsync();
        var worker = new BulkMetadataService(db);
        var job = await worker.EnqueueAsync();
        Assert.Equal("Pending", job.Status);
        Assert.Equal(2, job.Total);
        Assert.Equal(job.Id, (await worker.EnqueueAsync()).Id);
        var metadata = DispatchProxy.Create<IMetadataResolutionService, MetadataStub>();
        var stub = (MetadataStub)(object)metadata;
        stub.Fail = true;
        await worker.ProcessNextAsync(metadata, NullLogger.Instance, CancellationToken.None);
        Assert.Equal(1, (await worker.GetLatestAsync())!.Failed);

        // New scope simulates a server restart; checkpoint, not in-memory task state, owns progress.
        await using var nextDb = new JellywatchDbContext(options);
        var resumed = new BulkMetadataService(nextDb);
        stub.Fail = false;
        await resumed.ProcessNextAsync(metadata, NullLogger.Instance, CancellationToken.None);
        var result = (await resumed.GetLatestAsync())!;
        Assert.Equal("CompletedWithErrors", result.Status);
        Assert.Equal(2, result.Processed);
        Assert.Equal(1, result.Succeeded);
        Assert.Contains("provider unavailable", result.LastError);
        Assert.NotEqual(job.Id, (await resumed.EnqueueAsync()).Id);
    }

    [Fact]
    public async Task ShutdownCancellationDoesNotAdvanceCheckpoint()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new JellywatchDbContext(new DbContextOptionsBuilder<JellywatchDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        db.MediaItems.Add(new MediaItem { Title = "One" });
        await db.SaveChangesAsync();
        var service = new BulkMetadataService(db);
        await service.EnqueueAsync();
        using var cts = new CancellationTokenSource();
        var metadata = DispatchProxy.Create<IMetadataResolutionService, MetadataStub>();
        ((MetadataStub)(object)metadata).Cancellation = cts;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ProcessNextAsync(metadata, NullLogger.Instance, cts.Token));
        Assert.Equal(0, (await service.GetLatestAsync())!.Processed);
    }

    public class MetadataStub : DispatchProxy
    {
        public bool Fail { get; set; }
        public CancellationTokenSource? Cancellation { get; set; }
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            Assert.Equal(nameof(IMetadataResolutionService.RefreshMediaItemAsync), targetMethod!.Name);
            Assert.Equal(false, args![2]);
            if (Cancellation is not null)
            {
                Cancellation.Cancel();
                return Task.FromCanceled(Cancellation.Token);
            }
            return Fail ? Task.FromException(new InvalidOperationException("provider unavailable")) : Task.CompletedTask;
        }
    }
}
