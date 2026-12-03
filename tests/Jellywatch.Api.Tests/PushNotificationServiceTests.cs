using Jellywatch.Api.Application.Interfaces;
using Jellywatch.Api.Application.Services;
using Jellywatch.Api.Configuration;
using Jellywatch.Api.Domain.Entities;
using Jellywatch.Api.Domain.Enums;
using Jellywatch.Api.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Jellywatch.Api.Tests;

public sealed class PushNotificationServiceTests : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private JellywatchDbContext _context = null!;
    private FakePushSender _sender = null!;
    private PushNotificationService _service = null!;
    private User _alice = null!;
    private User _bob = null!;
    private int _seriesMediaItemId;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _context = new JellywatchDbContext(new DbContextOptionsBuilder<JellywatchDbContext>().UseSqlite(_connection).Options);
        await _context.Database.EnsureCreatedAsync();
        _alice = new User { JellyfinUserId = "alice", Username = "Alice", PreferredLanguage = "es" };
        _bob = new User { JellyfinUserId = "bob", Username = "Bob", PreferredLanguage = "en" };
        _context.Users.AddRange(_alice, _bob);
        await _context.SaveChangesAsync();
        Assert.True(_alice.NotifySeasonUpdates);
        Assert.True(_bob.NotifySeasonUpdates);
        var aliceProfile = new Profile { UserId = _alice.Id, JellyfinUserId = "alice-profile", DisplayName = "Alice" };
        var bobProfile = new Profile { UserId = _bob.Id, JellyfinUserId = "bob-profile", DisplayName = "Bob" };
        var unownedProfile = new Profile { UserId = null, JellyfinUserId = "unowned-profile", DisplayName = "Unowned" };
        var item = new MediaItem { MediaType = MediaType.Series, Title = "Marshals", TmdbId = 12345 };
        _context.AddRange(aliceProfile, bobProfile, unownedProfile, item);
        await _context.SaveChangesAsync();
        _seriesMediaItemId = item.Id;
        _context.ProfileWatchStates.AddRange(
            State(aliceProfile.Id, WatchState.InProgress),
            State(bobProfile.Id, WatchState.Unseen),
            State(unownedProfile.Id, WatchState.Seen));
        _context.PushSubscriptions.AddRange(Subscription(_alice.Id, "https://push.test/alice"), Subscription(_bob.Id, "https://push.test/bob"));
        await _context.SaveChangesAsync();
        _sender = new FakePushSender();
        _service = CreateService();
    }

    public async Task DisposeAsync()
    {
        await _context.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task NewSeason_QueuesOnceOnlyForSubscribedUsersFollowingTheSeries()
    {
        await _service.NotifyNewSeasonAsync(_seriesMediaItemId, 2, "Season 2");
        await _service.NotifyNewSeasonAsync(_seriesMediaItemId, 2, "Season 2");

        var deliveries = await _context.PushNotificationDeliveries.ToListAsync();
        Assert.Single(deliveries);
        Assert.Equal(_alice.Id, deliveries[0].UserId);
        Assert.Equal("new-season:12345:2", deliveries[0].EventKey);
    }

    [Fact]
    public async Task SeasonNotificationPreference_DefaultsEnabledAndCanBeDisabled()
    {
        Assert.True(await _service.GetSeasonNotificationsPreferenceAsync(_alice.Id, CancellationToken.None));
        Assert.False(await _service.SetSeasonNotificationsPreferenceAsync(_alice.Id, false, CancellationToken.None));

        await _service.NotifyNewSeasonAsync(_seriesMediaItemId, 3, "Season 3");

        Assert.Empty(await _context.PushNotificationDeliveries.ToListAsync());
    }

    [Fact]
    public async Task Premiere_UsesExactEpisodeAirTimeAndUpdatesPendingDateWithoutDuplicate()
    {
        var date = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(14)).ToString("yyyy-MM-dd");
        await _service.ScheduleSeasonPremiereAsync(_seriesMediaItemId, 2, "Season 2", date);
        var first = await _context.PushNotificationDeliveries.SingleAsync();
        var madrid = TimeZoneInfo.FindSystemTimeZoneById(OperatingSystem.IsWindows() ? "Romance Standard Time" : "Europe/Madrid");
        var expectedFirst = TimeZoneInfo.ConvertTimeToUtc(DateOnly.Parse(date).ToDateTime(new TimeOnly(9, 0), DateTimeKind.Unspecified), madrid);
        Assert.Equal(expectedFirst, first.DueAtUtc);

        var revisedDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(20)).ToString("yyyy-MM-dd");
        await _service.ScheduleSeasonPremiereAsync(_seriesMediaItemId, 2, "Season 2", revisedDate);

        var updated = await _context.PushNotificationDeliveries.SingleAsync();
        var expectedRevised = TimeZoneInfo.ConvertTimeToUtc(DateOnly.Parse(revisedDate).ToDateTime(new TimeOnly(9, 0), DateTimeKind.Unspecified), madrid);
        Assert.Equal(expectedRevised, updated.DueAtUtc);
        Assert.Equal(_alice.Id, updated.UserId);
    }

    [Fact]
    public async Task DispatchDue_SendsDeliveryAndMarksItSent()
    {
        await _service.NotifyNewSeasonAsync(_seriesMediaItemId, 2, "Season 2");

        var sent = await _service.DispatchDueAsync(CancellationToken.None);

        Assert.Equal(1, sent);
        var delivery = await _context.PushNotificationDeliveries.SingleAsync();
        Assert.Equal("Sent", delivery.Status);
        Assert.Contains("Nueva temporada", _sender.Payloads.Single());
    }

    private ProfileWatchState State(int profileId, WatchState state) => new()
    {
        ProfileId = profileId,
        MediaItemId = _seriesMediaItemId,
        State = state,
        LastUpdated = DateTime.UtcNow
    };

    private static PushSubscription Subscription(int userId, string endpoint) => new()
    {
        UserId = userId,
        Endpoint = endpoint,
        P256dh = "public-key",
        Auth = "auth-key",
        IsActive = true,
        CreatedAt = DateTime.UtcNow,
        UpdatedAt = DateTime.UtcNow
    };

    private PushNotificationService CreateService() => new(
        _context,
        _sender,
        Options.Create(new WebPushSettings { Enabled = true, PublicKey = "public", PrivateKey = "private", Subject = "mailto:test@example.com", MaxAttempts = 3 }),
        NullLogger<PushNotificationService>.Instance);

    private sealed class FakePushSender : IWebPushSender
    {
        public List<string> Payloads { get; } = [];
        public Task<WebPushSendResult> SendAsync(PushSubscription subscription, string payload, CancellationToken cancellationToken)
        {
            Payloads.Add(payload);
            return Task.FromResult(new WebPushSendResult(true));
        }
    }
}
