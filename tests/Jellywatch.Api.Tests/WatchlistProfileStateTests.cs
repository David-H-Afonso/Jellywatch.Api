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

    [Fact]
    public async Task PendingInvitationsAreShownToWhoCanInviteAndCanBeCancelled()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<JellywatchDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var db = new JellywatchDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var owner = new User { Username = "owner", JellyfinUserId = "jf-owner" };
        var guest = new User { Username = "guest", JellyfinUserId = "jf-guest" };
        var invited = new User { Username = "invited", JellyfinUserId = "jf-invited" };
        db.Users.AddRange(owner, guest, invited);
        await db.SaveChangesAsync();
        var watchlist = new Watchlist { Name = "Shared", OwnerUserId = owner.Id };
        db.Watchlists.Add(watchlist);
        await db.SaveChangesAsync();
        db.WatchlistMembers.AddRange(
            new WatchlistMember { WatchlistId = watchlist.Id, UserId = owner.Id, Role = WatchlistRole.Owner },
            new WatchlistMember { WatchlistId = watchlist.Id, UserId = guest.Id, Role = WatchlistRole.Member });
        await db.SaveChangesAsync();

        using var provider = CreateServiceProvider(options);
        var service = new WatchlistService(
            db,
            metadata: null!,
            playlistSync: new PlaylistSyncStub(),
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<WatchlistService>.Instance);
        var invitation = await service.InviteMemberAsync(
            owner.Id,
            watchlist.Id,
            new InviteWatchlistMemberDto { UserId = invited.Id, Role = WatchlistRole.Member });

        var seenByOwner = await service.GetWatchlistAsync(owner.Id, watchlist.Id, null);
        var seenByGuest = await service.GetWatchlistAsync(guest.Id, watchlist.Id, null);
        Assert.Equal("invited", Assert.Single(seenByOwner.Data!.SentInvitations).Username);
        Assert.Empty(seenByGuest.Data!.SentInvitations);

        Assert.Equal(403, (await service.CancelInvitationAsync(guest.Id, watchlist.Id, invitation.Data!.Id)).StatusCode);
        Assert.True((await service.CancelInvitationAsync(owner.Id, watchlist.Id, invitation.Data!.Id)).Success);
        Assert.Empty((await service.GetWatchlistAsync(owner.Id, watchlist.Id, null)).Data!.SentInvitations);
        Assert.Equal(404, (await service.AcceptInvitationAsync(invited.Id, invitation.Data!.Id)).StatusCode);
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
