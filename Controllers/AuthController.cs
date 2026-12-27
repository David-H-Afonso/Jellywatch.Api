using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Jellywatch.Api.Application.Interfaces;
using Jellywatch.Api.Application.Services;
using Jellywatch.Api.Contracts;
using Jellywatch.Api.Infrastructure.Persistence;

namespace Jellywatch.Api.Controllers;

[Route("api/[controller]")]
public class AuthController : BaseApiController
{
    private readonly JellywatchDbContext _context;
    private readonly IAuthService _authService;
    private readonly LoginThrottle _throttle;

    public AuthController(JellywatchDbContext context, IAuthService authService, LoginThrottle throttle)
    {
        _throttle = throttle;
        _context = context;
        _authService = authService;
    }

    private string? CurrentSessionId => User.FindFirst(AuthService.SessionClaim)?.Value;

    [AllowAnonymous]
    [HttpPost("login")]
    [EnableRateLimiting("login")]
    public async Task<ActionResult<LoginResponse>> Login([FromBody] JellyfinLoginRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.ServerUrl) || string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrWhiteSpace(request.Password))
        {
            return BadRequest(new { message = "ServerUrl, Username and Password are required." });
        }

        if (!_throttle.TryEnter(request.Username))
        {
            return StatusCode(StatusCodes.Status429TooManyRequests, new { message = "Too many attempts. Try again in a few minutes." });
        }

        var response = await _authService.LoginAsync(request, Request.Headers.UserAgent.ToString());
        return response is null
            ? Unauthorized(new { message = "Invalid Jellyfin credentials." })
            : Ok(response);
    }

    [HttpGet("me")]
    public async Task<ActionResult<UserMeResponse>> Me()
    {
        var userId = CurrentUserId;
        if (!userId.HasValue) return Unauthorized();

        var user = await _context.Users
            .Include(u => u.Profiles)
            .FirstOrDefaultAsync(u => u.Id == userId.Value);

        if (user == null) return NotFound(new { message = "User not found." });

        return Ok(new UserMeResponse
        {
            Id = user.Id,
            JellyfinUserId = user.JellyfinUserId,
            Username = user.Username,
            IsAdmin = user.IsAdmin,
            AvatarUrl = user.AvatarUrl,
            PreferredLanguage = user.PreferredLanguage,
            Profiles = user.Profiles.Select(p => new ProfileDto
            {
                Id = p.Id,
                DisplayName = p.DisplayName,
                IsJoint = p.IsJoint,
                JellyfinUserId = p.JellyfinUserId
            }).ToList()
        });
    }

    [HttpPost("logout")]
    public async Task<IActionResult> Logout()
    {
        if (CurrentUserId is { } userId && CurrentSessionId is { } sessionId)
            await _authService.RevokeSessionAsync(userId, sessionId);
        return Ok(new { message = "Logged out successfully." });
    }

    [HttpGet("sessions")]
    public async Task<ActionResult<List<UserSessionDto>>> GetSessions()
    {
        if (CurrentUserId is not { } userId) return Unauthorized();
        return Ok(await _authService.GetSessionsAsync(userId, CurrentSessionId));
    }

    [HttpDelete("sessions/{id}")]
    public async Task<IActionResult> RevokeSession(string id)
    {
        if (CurrentUserId is not { } userId) return Unauthorized();
        return await _authService.RevokeSessionAsync(userId, id) ? NoContent() : NotFound(new { message = "Session not found." });
    }

    [HttpDelete("sessions")]
    public async Task<IActionResult> RevokeOtherSessions()
    {
        if (CurrentUserId is not { } userId) return Unauthorized();
        await _authService.RevokeOtherSessionsAsync(userId, CurrentSessionId);
        return NoContent();
    }
}
