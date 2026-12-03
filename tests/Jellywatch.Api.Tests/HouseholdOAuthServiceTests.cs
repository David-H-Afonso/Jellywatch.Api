using System.Security.Cryptography;
using System.Text;
using Jellywatch.Api.Application.Services;
using Jellywatch.Api.Configuration;
using Jellywatch.Api.Contracts;
using Jellywatch.Api.Domain.Entities;
using Jellywatch.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;

namespace Jellywatch.Api.Tests;

public sealed class HouseholdOAuthServiceTests : IAsyncLifetime
{
    private const string RedirectUri = "https://household.test/api/integrations/callback/provider";
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private JellywatchDbContext _context = null!;
    private HouseholdIntegrationAccess _access = null!;
    private HouseholdOAuthService _service = null!;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _context = new JellywatchDbContext(new DbContextOptionsBuilder<JellywatchDbContext>()
            .UseSqlite(_connection)
            .Options);
        await _context.Database.EnsureCreatedAsync();

        var userA = new User { JellyfinUserId = "user-a", Username = "Alice" };
        var userB = new User { JellyfinUserId = "user-b", Username = "Bob" };
        _context.Users.AddRange(userA, userB);
        await _context.SaveChangesAsync();
        _context.Profiles.AddRange(
            new Profile { UserId = userA.Id, JellyfinUserId = "profile-a", DisplayName = "Alice profile" },
            new Profile { UserId = userB.Id, JellyfinUserId = "profile-b", DisplayName = "Bob profile" });
        await _context.SaveChangesAsync();

        _access = new HouseholdIntegrationAccess(_context);
        _service = new HouseholdOAuthService(_context, _access, Options.Create(new HouseholdIntegrationSettings
        {
            ClientId = "household",
            RedirectUris = [RedirectUri],
            AccessTokenMinutes = 15,
            RefreshTokenDays = 30,
            AuthorizationCodeMinutes = 5,
        }));
    }

    public async Task DisposeAsync()
    {
        await _context.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Authorize_RequiresS256AndAnExactRegisteredRedirect()
    {
        var profileA = await ProfileId("profile-a");
        var plain = AuthorizationRequest(profileA, RedirectUri);
        plain.CodeChallengeMethod = "plain";
        var plainResult = await _service.AuthorizeAsync(await UserId("user-a"), plain);

        var redirectMismatch = AuthorizationRequest(profileA, RedirectUri + "/extra");
        var redirectResult = await _service.AuthorizeAsync(await UserId("user-a"), redirectMismatch);

        Assert.False(plainResult.Success);
        Assert.Equal("invalid_request", plainResult.Error);
        Assert.False(redirectResult.Success);
        Assert.Equal("invalid_request", redirectResult.Error);
        Assert.Empty(await _context.HouseholdConnections.ToListAsync());
    }

    [Fact]
    public async Task Authorize_RejectsAProfileOwnedByAnotherUser()
    {
        var result = await _service.AuthorizeAsync(
            await UserId("user-a"),
            AuthorizationRequest(await ProfileId("profile-b"), RedirectUri));

        Assert.False(result.Success);
        Assert.Equal(StatusCodes.Status403Forbidden, result.StatusCode);
        Assert.Empty(await _context.HouseholdConnections.ToListAsync());
    }

    [Fact]
    public async Task Deny_ReturnsOnlyToRegisteredRedirectWithUnchangedState()
    {
        var request = AuthorizationRequest(await ProfileId("profile-a"), RedirectUri);
        request.Approved = false;
        request.ProfileId = null;

        var result = await _service.AuthorizeAsync(await UserId("user-a"), request);
        var query = QueryHelpers.ParseQuery(new Uri(result.Data!.RedirectUri).Query);

        Assert.True(result.Success);
        Assert.Equal("access_denied", query["error"]);
        Assert.Equal(request.State, query["state"]);
        Assert.False(query.ContainsKey("code"));
        Assert.Empty(await _context.HouseholdConnections.ToListAsync());
    }

    [Fact]
    public async Task AuthorizationCode_IsHashedPkceBoundAndSingleUse()
    {
        var verifier = Verifier();
        var authorized = await Authorize(await UserId("user-a"), await ProfileId("profile-a"), verifier);
        var code = QueryHelpers.ParseQuery(new Uri(authorized.RedirectUri).Query)["code"].Single()!;

        var storedCode = await _context.HouseholdAuthorizationCodes.SingleAsync();
        Assert.NotEqual(code, storedCode.CodeHash);
        Assert.Equal(HouseholdTokenProtector.Hash(code), storedCode.CodeHash);

        var wrongPkce = await _service.ExchangeAsync(CodeExchange(code, new string('B', 43)));
        var firstUse = await _service.ExchangeAsync(CodeExchange(code, verifier));
        var replay = await _service.ExchangeAsync(CodeExchange(code, verifier));

        Assert.False(wrongPkce.Success);
        Assert.True(firstUse.Success);
        Assert.False(replay.Success);
        Assert.Equal("invalid_grant", replay.Error);
        Assert.DoesNotContain(firstUse.Data!.AccessToken, await _context.HouseholdAccessTokens.Select(x => x.TokenHash).ToListAsync());
        Assert.DoesNotContain(firstUse.Data.RefreshToken, await _context.HouseholdRefreshTokens.Select(x => x.TokenHash).ToListAsync());
    }

    [Fact]
    public async Task Refresh_RotatesAndReuseRevokesOnlyItsConnectionFamily()
    {
        var alice = await IssueTokens("user-a", "profile-a");
        var bob = await IssueTokens("user-b", "profile-b");

        var aliceRotated = await _service.ExchangeAsync(new HouseholdTokenRequest
        {
            GrantType = "refresh_token",
            ClientId = "household",
            RefreshToken = alice.RefreshToken,
        });
        var reuse = await _service.ExchangeAsync(new HouseholdTokenRequest
        {
            GrantType = "refresh_token",
            ClientId = "household",
            RefreshToken = alice.RefreshToken,
        });

        Assert.True(aliceRotated.Success);
        Assert.NotEqual(alice.RefreshToken, aliceRotated.Data!.RefreshToken);
        Assert.False(reuse.Success);
        Assert.False((await Access(aliceRotated.Data.AccessToken)).IsAllowed);
        Assert.True((await Access(bob.AccessToken)).IsAllowed);
    }

    [Fact]
    public async Task Revoke_IsIdempotentAndDoesNotCrossConnections()
    {
        var alice = await IssueTokens("user-a", "profile-a");
        var bob = await IssueTokens("user-b", "profile-b");

        await _service.RevokeAsync(alice.AccessToken);
        await _service.RevokeAsync(alice.AccessToken);

        Assert.False((await Access(alice.AccessToken)).IsAllowed);
        Assert.True((await Access(bob.AccessToken)).IsAllowed);
        Assert.Equal("active", (await _context.HouseholdConnections.SingleAsync(x => x.Id == bob.ConnectionId)).Status);
    }

    [Fact]
    public async Task PersistentRefresh_ReusesItsCredentialUntilRevoked()
    {
        var pair = await IssueTokens("user-a", "profile-a");
        var request = new HouseholdTokenRequest
        {
            GrantType = "refresh_token", ClientId = "household", RefreshToken = pair.RefreshToken, PersistentRefreshGrant = true,
        };
        Assert.True((await _service.ExchangeAsync(request)).Success);
        request.PersistentRefreshGrant = false;
        var retry = await _service.ExchangeAsync(request);
        Assert.True(retry.Success);
        Assert.True(retry.Data!.PersistentRefreshGrant);
        Assert.Equal(pair.RefreshToken, retry.Data.RefreshToken);
        Assert.NotEqual(pair.AccessToken, retry.Data.AccessToken);
        Assert.Equal(DateTime.MaxValue, (await _context.HouseholdRefreshTokens.SingleAsync()).ExpiresAt);

        await _service.RevokeAsync(pair.RefreshToken);
        Assert.False((await _service.ExchangeAsync(request)).Success);
        Assert.False((await Access(retry.Data.AccessToken)).IsAllowed);
    }

    private async Task<HouseholdAuthorizeResponse> Authorize(int userId, int profileId, string verifier)
    {
        var request = AuthorizationRequest(profileId, RedirectUri, verifier);
        var result = await _service.AuthorizeAsync(userId, request);
        Assert.True(result.Success);
        return result.Data!;
    }

    private async Task<HouseholdTokenResponse> IssueTokens(string jellyfinUserId, string jellyfinProfileId)
    {
        var verifier = Verifier();
        var authorized = await Authorize(await UserId(jellyfinUserId), await ProfileId(jellyfinProfileId), verifier);
        var code = QueryHelpers.ParseQuery(new Uri(authorized.RedirectUri).Query)["code"].Single()!;
        var exchange = await _service.ExchangeAsync(CodeExchange(code, verifier));
        Assert.True(exchange.Success);
        return exchange.Data!;
    }

    private async Task<Jellywatch.Api.Application.Interfaces.HouseholdAccessResult> Access(string token)
    {
        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = $"Bearer {token}";
        return await _access.AuthorizeAsync(context, HouseholdScopes.ProfileRead);
    }

    private static HouseholdAuthorizeRequest AuthorizationRequest(int profileId, string redirectUri, string? verifier = null) => new()
    {
        ClientId = "household",
        RedirectUri = redirectUri,
        State = "unguessable-state-value-123456789",
        CodeChallenge = Challenge(verifier ?? Verifier()),
        CodeChallengeMethod = "S256",
        Scopes = [HouseholdScopes.ProfileRead, HouseholdScopes.ActivityRead],
        ProfileId = profileId,
        Approved = true,
    };

    private static HouseholdTokenRequest CodeExchange(string code, string verifier) => new()
    {
        GrantType = "authorization_code",
        ClientId = "household",
        RedirectUri = RedirectUri,
        Code = code,
        CodeVerifier = verifier,
    };

    private async Task<int> UserId(string jellyfinId) =>
        await _context.Users.Where(x => x.JellyfinUserId == jellyfinId).Select(x => x.Id).SingleAsync();

    private async Task<int> ProfileId(string jellyfinId) =>
        await _context.Profiles.Where(x => x.JellyfinUserId == jellyfinId).Select(x => x.Id).SingleAsync();

    private static string Verifier() => new('A', 64);

    private static string Challenge(string verifier) =>
        Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
