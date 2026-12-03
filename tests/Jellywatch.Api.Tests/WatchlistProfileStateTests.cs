using Jellywatch.Api.Application;
using Jellywatch.Api.Application.Interfaces;
using Jellywatch.Api.Application.Services;
using Jellywatch.Api.Contracts;
using Jellywatch.Api.Domain.Entities;
using Jellywatch.Api.Domain.Enums;
using Jellywatch.Api.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellywatch.Api.Tests;

public class WatchlistProfileStateTests
{
    [Fact]
    public async Task AddingSeriesCreatesOneUnseenDashboardStateForSelectedProfile()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<JellywatchDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var db = new JellywatchDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var user = new User { Username = "owner", JellyfinUserId = "jf-owner" };
        db.Users.Add(user);
        await db.SaveChangesAsync();

        var profile = new Profile { UserId = user.Id, DisplayName = "Main", JellyfinUserId = "jf-owner" };
        var firstWatchlist = new Watchlist { Name = "First", OwnerUserId = user.Id };
        var secondWatchlist = new Watchlist { Name = "Second", OwnerUserId = user.Id };
        var mediaItem = new MediaItem { Title = "Test Series", MediaType = MediaType.Series };
        db.AddRange(profile, firstWatchlist, secondWatchlist, mediaItem);
        await db.SaveChangesAsync();

        db.WatchlistMembers.AddRange(
            new WatchlistMember { WatchlistId = firstWatchlist.Id, UserId = user.Id, Role = WatchlistRole.Owner },
            new WatchlistMember { WatchlistId = secondWatchlist.Id, UserId = user.Id, Role = WatchlistRole.Owner });
        await db.SaveChangesAsync();

        using var provider = CreateServiceProvider(options);
        var watchlistService = new WatchlistService(
            db,
            metadata: null!,
            playlistSync: new PlaylistSyncStub(),
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<WatchlistService>.Instance);

        var first = await watchlistService.AddItemAsync(
            user.Id,
            firstWatchlist.Id,
            new AddWatchlistItemDto { MediaItemId = mediaItem.Id },
            profile.Id);
        var second = await watchlistService.AddItemAsync(
            user.Id,
            secondWatchlist.Id,
            new AddWatchlistItemDto { MediaItemId = mediaItem.Id },
            profile.Id);

        Assert.True(first.Success);
        Assert.True(second.Success);
        var state = await db.ProfileWatchStates.SingleAsync();
        Assert.Equal(profile.Id, state.ProfileId);
        Assert.Equal(mediaItem.Id, state.MediaItemId);
        Assert.Equal(WatchState.Unseen, state.State);
        Assert.True(state.IncludeInDashboard);
    }

    [Fact]
    public async Task AddingSeriesEnablesDashboardWithoutOverwritingExistingProfileState()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<JellywatchDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var db = new JellywatchDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var user = new User { Username = "owner", JellyfinUserId = "jf-owner" };
        db.Users.Add(user);
        await db.SaveChangesAsync();

        var profile = new Profile { UserId = user.Id, DisplayName = "Main", JellyfinUserId = "jf-owner" };
        var watchlist = new Watchlist { Name = "Queue", OwnerUserId = user.Id };
        var mediaItem = new MediaItem { Title = "Existing Series", MediaType = MediaType.Series };
        db.AddRange(profile, watchlist, mediaItem);
        await db.SaveChangesAsync();
        db.WatchlistMembers.Add(new WatchlistMember
        {
            WatchlistId = watchlist.Id,
            UserId = user.Id,
            Role = WatchlistRole.Owner,
        });
        var existingState = new ProfileWatchState
        {
            ProfileId = profile.Id,
            MediaItemId = mediaItem.Id,
            State = WatchState.Seen,
            UserRating = 8.5m,
            IsManualOverride = true,
            IncludeInDashboard = false,
        };
        db.ProfileWatchStates.Add(existingState);
        await db.SaveChangesAsync();

        using var provider = CreateServiceProvider(options);
        var watchlistService = new WatchlistService(
            db,
            metadata: null!,
            playlistSync: new PlaylistSyncStub(),
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<WatchlistService>.Instance);

        var result = await watchlistService.AddItemAsync(
            user.Id,
            watchlist.Id,
            new AddWatchlistItemDto { MediaItemId = mediaItem.Id },
            profile.Id);

        Assert.True(result.Success);
        var state = await db.ProfileWatchStates.SingleAsync();
        Assert.Equal(WatchState.Seen, state.State);
        Assert.Equal(8.5m, state.UserRating);
        Assert.True(state.IsManualOverride);
        Assert.True(state.IncludeInDashboard);
    }

    private static ServiceProvider CreateServiceProvider(DbContextOptions<JellywatchDbContext> options)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => new JellywatchDbContext(options));
        services.AddScoped<IJellyfinPlaylistSyncService>(_ => new PlaylistSyncStub());
        return services.BuildServiceProvider();
    }

    private sealed class PlaylistSyncStub : IJellyfinPlaylistSyncService
    {
        public Task<ServiceResult<PlaylistSyncPreviewDto>> PreviewSyncAsync(int watchlistId, int currentUserId) =>
            throw new NotSupportedException();

        public Task<ServiceResult> CreatePlaylistFromWatchlistAsync(int watchlistId, string jellyfinUserId) =>
            throw new NotSupportedException();

        public Task<ServiceResult> SyncPlaylistAsync(int watchlistId) =>
            throw new NotSupportedException();

        public Task<ServiceResult> UnlinkPlaylistAsync(int watchlistId) =>
            throw new NotSupportedException();
    }
}
