using System.IdentityModel.Tokens.Jwt;
using Jellywatch.Api.Application.Services;
using Jellywatch.Api.Configuration;
using Jellywatch.Api.Contracts;
using Jellywatch.Api.Domain.Entities;
using Jellywatch.Api.Infrastructure.ExternalServices;
using Jellywatch.Api.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Reflection;
using Xunit;

namespace Jellywatch.Api.Tests;

public sealed class AuthServiceTests : IDisposable
{
    private const string Home = "https://jellyfin.example.test";
    private const string Lan = "http://192.168.1.10:8097";
    private const string Foreign = "https://foreign.example.test";

    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly JellywatchDbContext _context;
    private readonly FakeJellyfin _jellyfin;

    public AuthServiceTests()
    {
        _connection.Open();
        _context = new JellywatchDbContext(new DbContextOptionsBuilder<JellywatchDbContext>().UseSqlite(_connection).Options);
        _context.Database.Migrate();
        _jellyfin = FakeJellyfin.Create(out _client);
    }

    private readonly IJellyfinApiClient _client;

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    private AuthService Service(params string[] allowed) => new(
        Options.Create(new JwtSettings()),
        Options.Create(new JellyfinSettings { BaseUrl = Home, AllowedUrls = allowed.ToList() }),
        _context, _client, NullLogger<AuthService>.Instance);

    private static JellyfinLoginRequest Login(string server) => new() { ServerUrl = server, Username = "ana", Password = "1" };

    private async Task AddOwnerAsync()
    {
        _context.Users.Add(new User { JellyfinUserId = "ana-id", Username = "ana", IsAdmin = true, JellyfinServerUrl = Home });
        await _context.SaveChangesAsync();
        _context.ChangeTracker.Clear();
    }

    [Theory]
    [InlineData("https://JELLYFIN.example.test/")]
    [InlineData("https://jellyfin.example.test:443")]
    [InlineData(Lan + "/")]
    public async Task An_allowed_server_signs_in_however_it_is_written(string server)
    {
        var response = await Service(Home, Lan).LoginAsync(Login(server), "Firefox");
        Assert.NotNull(response);
        Assert.Equal("ana", response.Username);
        Assert.True(response.IsAdmin);
    }

    [Theory]
    [InlineData(Foreign)]
    [InlineData("https://jellyfin.example.test.evil.test")]
    [InlineData("https://user@jellyfin.example.test")]
    [InlineData("https://jellyfin.example.test?x=1")]
    [InlineData("file:///etc/passwd")]
    [InlineData("jellyfin.example.test")]
    public async Task Any_other_server_is_rejected_without_being_contacted(string server)
    {
        Assert.Null(await Service(Home, Lan).LoginAsync(Login(server), null));
        Assert.Equal(0, _jellyfin.Calls);
        Assert.Empty(_context.Users);
    }

    [Fact]
    public async Task Without_a_list_an_unknown_server_cannot_enter_an_existing_account()
    {
        await AddOwnerAsync();
        Assert.Null(await Service().LoginAsync(Login(Foreign), null));
        Assert.Equal(Home, _context.Users.AsNoTracking().Single().JellyfinServerUrl);
        Assert.Empty(_context.UserSessions);
    }

    [Fact]
    public async Task Without_a_list_an_unknown_server_cannot_claim_a_tracked_profile()
    {
        _context.Users.Add(new User
        {
            JellyfinUserId = "owner", Username = "owner",
            Profiles = { new Profile { JellyfinUserId = "ana-id", DisplayName = "Ana" } }
        });
        await _context.SaveChangesAsync();
        Assert.Null(await Service().LoginAsync(Login(Foreign), null));
    }

    [Fact]
    public async Task Without_a_list_an_unknown_server_creates_a_plain_account_that_stays_plain()
    {
        for (var i = 0; i < 2; i++)
        {
            var response = await Service().LoginAsync(Login(Foreign), null);
            Assert.NotNull(response);
            Assert.False(response.IsAdmin);
            _context.ChangeTracker.Clear();
        }
        Assert.Single(_context.Profiles);
    }

    [Fact]
    public async Task Without_a_list_the_configured_server_keeps_working()
    {
        await AddOwnerAsync();
        Assert.True((await Service().LoginAsync(Login(Home), null))!.IsAdmin);
    }

    [Fact]
    public async Task A_server_that_answers_nonsense_looks_like_a_wrong_password()
    {
        _jellyfin.Failure = new System.Text.Json.JsonException();
        Assert.Null(await Service(Home).LoginAsync(Login(Home), null));
    }

    [Fact]
    public async Task Closing_a_session_ends_it_and_leaves_the_others()
    {
        var service = Service(Home);
        var user = (await service.LoginAsync(Login(Home), "Phone"))!.UserId;
        var current = Session((await service.LoginAsync(Login(Home), "PC"))!.Token);

        var sessions = await service.GetSessionsAsync(user, current);
        Assert.Equal(2, sessions.Count);
        var other = sessions.Single(s => !s.IsCurrent);
        Assert.Equal("Phone", other.Device);

        Assert.False(await service.RevokeSessionAsync(user + 1, other.Id));
        Assert.True(await service.IsSessionActiveAsync(other.Id, user));
        Assert.False(await service.IsSessionActiveAsync(other.Id, user + 1));

        Assert.Equal(1, await service.RevokeOtherSessionsAsync(user, current));
        Assert.False(await service.IsSessionActiveAsync(other.Id, user));
        Assert.True(await service.IsSessionActiveAsync(current, user));
    }

    [Fact]
    public async Task A_session_lasts_a_year_and_records_when_it_is_used()
    {
        var service = Service(Home);
        var response = (await service.LoginAsync(Login(Home), null))!;
        var token = new JwtSecurityTokenHandler().ReadJwtToken(response.Token);
        Assert.InRange((token.ValidTo - DateTime.UtcNow).TotalDays, 364.9, 365.1);

        var old = DateTime.UtcNow.AddDays(-3);
        await _context.UserSessions.ExecuteUpdateAsync(s => s.SetProperty(x => x.LastUsedAt, old));
        Assert.True(await service.IsSessionActiveAsync(Session(response.Token), response.UserId));
        Assert.True(_context.UserSessions.AsNoTracking().Single().LastUsedAt > old.AddDays(2));

        await _context.UserSessions.ExecuteUpdateAsync(s => s.SetProperty(x => x.ExpiresAt, old));
        Assert.False(await service.IsSessionActiveAsync(Session(response.Token), response.UserId));
    }

    [Fact]
    public void Attempts_are_limited_per_account_whatever_the_case()
    {
        using var throttle = new LoginThrottle();
        for (var i = 0; i < LoginThrottle.AttemptsPerWindow; i++) Assert.True(throttle.TryEnter("Ana"));
        Assert.False(throttle.TryEnter(" ana "));
        Assert.True(throttle.TryEnter("eva"));
    }

    private static string Session(string token) =>
        new JwtSecurityTokenHandler().ReadJwtToken(token).Claims.Single(c => c.Type == AuthService.SessionClaim).Value;

    public class FakeJellyfin : DispatchProxy
    {
        public int Calls { get; private set; }
        public Exception? Failure { get; set; }

        public static FakeJellyfin Create(out IJellyfinApiClient client)
        {
            client = Create<IJellyfinApiClient, FakeJellyfin>();
            return (FakeJellyfin)(object)client;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            Assert.Equal(nameof(IJellyfinApiClient.AuthenticateAsync), method!.Name);
            Calls++;
            if (Failure is not null) return Task.FromException<JellyfinAuthResult?>(Failure);
            return Task.FromResult<JellyfinAuthResult?>(new JellyfinAuthResult { UserId = "ana-id", Username = "ana", IsAdmin = true, AccessToken = "x" });
        }
    }
}
