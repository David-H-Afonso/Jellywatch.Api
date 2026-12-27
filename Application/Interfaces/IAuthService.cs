using Jellywatch.Api.Contracts;
using Jellywatch.Api.Domain.Entities;

namespace Jellywatch.Api.Application.Interfaces;

public interface IAuthService
{
    /// <summary>Signs in through Jellyfin. Every failure returns null so the caller cannot tell them apart.</summary>
    Task<LoginResponse?> LoginAsync(JellyfinLoginRequest request, string? device);
    string GenerateToken(User user, string sessionId, DateTime expiresAt);
    Task<bool> IsSessionActiveAsync(string sessionId, int userId);
    Task<List<UserSessionDto>> GetSessionsAsync(int userId, string? currentSessionId);
    Task<bool> RevokeSessionAsync(int userId, string sessionId);
    Task<int> RevokeOtherSessionsAsync(int userId, string? currentSessionId);
}
