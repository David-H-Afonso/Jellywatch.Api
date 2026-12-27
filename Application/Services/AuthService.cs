using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Jellywatch.Api.Application.Interfaces;
using Jellywatch.Api.Configuration;
using Jellywatch.Api.Contracts;
using Jellywatch.Api.Domain.Entities;
using Jellywatch.Api.Infrastructure.ExternalServices;
using Jellywatch.Api.Infrastructure.Persistence;

namespace Jellywatch.Api.Application.Services;

public class AuthService : IAuthService
{
    public const string SessionClaim = "session_id";
    private static readonly TimeSpan LastUsedPrecision = TimeSpan.FromHours(1);

    private readonly JwtSettings _jwtSettings;
    private readonly JellyfinSettings _jellyfinSettings;
    private readonly JellywatchDbContext _context;
    private readonly IJellyfinApiClient _jellyfinClient;
    private readonly ILogger<AuthService> _logger;

    public AuthService(IOptions<JwtSettings> jwtSettings, IOptions<JellyfinSettings> jellyfinSettings,
        JellywatchDbContext context, IJellyfinApiClient jellyfinClient, ILogger<AuthService> logger)
    {
        _jwtSettings = jwtSettings.Value;
        _jellyfinSettings = jellyfinSettings.Value;
        _context = context;
        _jellyfinClient = jellyfinClient;
        _logger = logger;
    }

    public async Task<LoginResponse?> LoginAsync(JellyfinLoginRequest request, string? device)
    {
        var serverUrl = JellyfinServerPolicy.Normalize(request.ServerUrl);
        if (serverUrl is null) return null;

        var allowed = JellyfinServerPolicy.NormalizeAll(_jellyfinSettings.AllowedUrls);
        if (allowed.Count > 0 && !allowed.Contains(serverUrl))
        {
            _logger.LogWarning("Sign-in rejected: the Jellyfin server is not in the allowed list");
            return null;
        }

        JellyfinAuthResult? jellyfin;
        try
        {
            jellyfin = await _jellyfinClient.AuthenticateAsync(serverUrl, request.Username, request.Password);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            _logger.LogWarning("Sign-in failed: the Jellyfin server did not give a valid answer ({Error})", ex.GetType().Name);
            return null;
        }
        if (jellyfin is null || string.IsNullOrWhiteSpace(jellyfin.UserId)) return null;

        // Anyone can run a server that answers with any user id. Only a configured one proves who the user is.
        var trusted = allowed.Count > 0 || serverUrl == JellyfinServerPolicy.Normalize(_jellyfinSettings.BaseUrl);
        var user = await _context.Users.Include(u => u.Profiles)
            .FirstOrDefaultAsync(u => u.JellyfinUserId == jellyfin.UserId);

        if (!trusted)
        {
            var isOwnServer = user is not null && JellyfinServerPolicy.Normalize(user.JellyfinServerUrl) == serverUrl;
            var idIsTaken = user is not null || await _context.Profiles.AnyAsync(p => p.JellyfinUserId == jellyfin.UserId);
            if (idIsTaken && !isOwnServer)
            {
                _logger.LogWarning("Sign-in rejected: an unknown Jellyfin server claimed an existing account");
                return null;
            }
        }

        if (user is null)
        {
            user = new User { JellyfinUserId = jellyfin.UserId, JellyfinServerUrl = serverUrl };
            _context.Users.Add(user);
        }

        user.Username = jellyfin.Username;
        user.AvatarUrl = jellyfin.AvatarUrl;
        user.JellyfinServerUrl = serverUrl;
        if (trusted) user.IsAdmin = jellyfin.IsAdmin;

        // Also restores the primary profile when it was deleted.
        if (!user.Profiles.Any(p => p.JellyfinUserId == jellyfin.UserId))
        {
            user.Profiles.Add(new Profile
            {
                JellyfinUserId = jellyfin.UserId,
                DisplayName = jellyfin.Username,
                IsJoint = false
            });
        }

        var now = DateTime.UtcNow;
        var session = new UserSession
        {
            Id = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),
            User = user,
            Device = string.IsNullOrWhiteSpace(device) ? null : device[..Math.Min(device.Length, 300)],
            CreatedAt = now,
            LastUsedAt = now,
            ExpiresAt = now.AddMinutes(_jwtSettings.ExpirationMinutes)
        };
        _context.UserSessions.Add(session);
        await _context.SaveChangesAsync();
        await _context.UserSessions.Where(s => s.UserId == user.Id && s.ExpiresAt <= now).ExecuteDeleteAsync();

        _logger.LogInformation("User {UserId} signed in", user.Id);
        return new LoginResponse
        {
            UserId = user.Id,
            Username = user.Username,
            Token = GenerateToken(user, session.Id, session.ExpiresAt),
            IsAdmin = user.IsAdmin
        };
    }

    public string GenerateToken(User user, string sessionId, DateTime expiresAt)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Name, user.Username),
            new(ClaimTypes.Role, user.IsAdmin ? "Admin" : "User"),
            new(SessionClaim, sessionId)
        };

        var tokenHandler = new JwtSecurityTokenHandler();
        var key = Encoding.UTF8.GetBytes(_jwtSettings.SecretKey);
        var tokenDescriptor = new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(claims),
            Expires = expiresAt,
            Issuer = _jwtSettings.Issuer,
            Audience = _jwtSettings.Audience,
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(key),
                SecurityAlgorithms.HmacSha256Signature)
        };

        return tokenHandler.WriteToken(tokenHandler.CreateToken(tokenDescriptor));
    }

    public async Task<bool> IsSessionActiveAsync(string sessionId, int userId)
    {
        var now = DateTime.UtcNow;
        var session = await _context.UserSessions.AsNoTracking()
            .Where(s => s.Id == sessionId && s.UserId == userId && s.ExpiresAt > now)
            .Select(s => new { s.LastUsedAt })
            .FirstOrDefaultAsync();
        if (session is null) return false;

        if (now - session.LastUsedAt > LastUsedPrecision)
        {
            await _context.UserSessions.Where(s => s.Id == sessionId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastUsedAt, now));
        }
        return true;
    }

    public Task<List<UserSessionDto>> GetSessionsAsync(int userId, string? currentSessionId)
    {
        var now = DateTime.UtcNow;
        return _context.UserSessions.AsNoTracking()
            .Where(s => s.UserId == userId && s.ExpiresAt > now)
            .OrderByDescending(s => s.LastUsedAt)
            .Select(s => new UserSessionDto
            {
                Id = s.Id,
                Device = s.Device,
                CreatedAt = DateTime.SpecifyKind(s.CreatedAt, DateTimeKind.Utc),
                LastUsedAt = DateTime.SpecifyKind(s.LastUsedAt, DateTimeKind.Utc),
                IsCurrent = s.Id == currentSessionId
            })
            .ToListAsync();
    }

    public async Task<bool> RevokeSessionAsync(int userId, string sessionId) =>
        await _context.UserSessions.Where(s => s.UserId == userId && s.Id == sessionId).ExecuteDeleteAsync() > 0;

    public Task<int> RevokeOtherSessionsAsync(int userId, string? currentSessionId) =>
        _context.UserSessions.Where(s => s.UserId == userId && s.Id != currentSessionId).ExecuteDeleteAsync();
}
