using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Jellywatch.Api.Configuration;
using Jellywatch.Api.Domain.Entities;
using Jellywatch.Api.Domain.Enums;
using Jellywatch.Api.Infrastructure.Persistence;
using Jellywatch.Api.Application.Interfaces;
using Jellywatch.Api.Application.Services;
using Jellywatch.Api.Infrastructure.BackgroundJobs;

namespace Jellywatch.Api.Controllers;

[Route("api/integrations/jellyfin")]
[ApiController]
[AllowAnonymous]
public class WebhookController : ControllerBase
{
    private readonly JellywatchDbContext _context;
    private readonly ISyncOrchestrationService _syncService;
    private readonly JellyfinSettings _settings;
    private readonly ILogger<WebhookController> _logger;

    public WebhookController(JellywatchDbContext context, ISyncOrchestrationService syncService, IOptions<JellyfinSettings> settings, ILogger<WebhookController> logger)
    {
        _context = context;
        _syncService = syncService;
        _settings = settings.Value;
        _logger = logger;
    }

    [HttpPost]
    [HttpPost("webhook")]
    public async Task<IActionResult> ReceiveWebhook()
    {
        _logger.LogInformation("Webhook request received from {RemoteIp}", HttpContext.Connection.RemoteIpAddress);

        string rawPayload;
        using (var reader = new StreamReader(Request.Body))
        {
            rawPayload = await reader.ReadToEndAsync();
        }

        var log = new WebhookEventLog
        {
            RawPayload = rawPayload,
            ReceivedAt = DateTime.UtcNow,
        };

        // Validate webhook secret if configured
        if (!string.IsNullOrEmpty(_settings.WebhookSecret))
        {
            var secret = Request.Headers["X-Webhook-Secret"].FirstOrDefault();
            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(secret ?? string.Empty), Encoding.UTF8.GetBytes(_settings.WebhookSecret)))
            {
                // Anyone can reach this endpoint: keep the rejection, not what they sent.
                log.RawPayload = string.Empty;
                _logger.LogWarning("Webhook request rejected — invalid secret");
                log.EventType = "Rejected";
                log.Success = false;
                log.ErrorMessage = "Invalid webhook secret";
                log.ProcessedAt = DateTime.UtcNow;
                _context.WebhookEventLogs.Add(log);
                await _context.SaveChangesAsync();
                return Unauthorized();
            }
        }

        try
        {
            using var doc = JsonDocument.Parse(rawPayload);
            var root = doc.RootElement;

            var eventType = root.TryGetProperty("NotificationType", out var notifType)
                ? notifType.GetString()
                : root.TryGetProperty("Event", out var evt) ? evt.GetString() : "Unknown";

            log.EventType = eventType ?? "Unknown";

			// Process relevant events
			if (eventType is "PlaybackStart" or "PlaybackStop" or "PlaybackProgress" or "UserDataSaved")
			{
				var saveReason = root.TryGetProperty("SaveReason", out var saveReasonValue)
					? saveReasonValue.GetString()
					: null;
				bool? played = root.TryGetProperty("Played", out var playedValue) && playedValue.ValueKind is JsonValueKind.True or JsonValueKind.False
					? playedValue.GetBoolean()
					: null;

				if (eventType == "UserDataSaved" && (saveReason == "Import" || played != true))
				{
					log.Success = true;
					log.ProcessedAt = DateTime.UtcNow;
					log.ErrorMessage = saveReason == "Import"
						? "Ignored UserDataSaved import event"
						: "Ignored UserDataSaved event without Played=true";
					_logger.LogDebug("Ignored Jellyfin UserDataSaved event (SaveReason={SaveReason}, Played={Played})", saveReason, played);
				}
				else
				{
				var userId = root.TryGetProperty("UserId", out var uid) ? uid.GetString() : null;
				var itemId = root.TryGetProperty("ItemId", out var iid) ? iid.GetString() : null;

				if (userId != null && itemId != null)
				{
                    // Find profile by Jellyfin user ID
                    var profile = _context.Profiles.FirstOrDefault(p => p.JellyfinUserId == userId);
                    if (profile != null)
                    {
                        var watchEventType = eventType switch
                        {
                            "PlaybackStart" => WatchEventType.Started,
                            "PlaybackStop" => WatchEventType.Stopped,
                            "PlaybackProgress" => WatchEventType.Progress,
                            "UserDataSaved" => WatchEventType.Finished,
                            _ => WatchEventType.Progress,
                        };

                        long positionTicks = root.TryGetProperty("PlaybackPositionTicks", out var posTicks)
                            ? posTicks.GetInt64()
                            : 0;

						await _syncService.ProcessWatchEventAsync(
							profile.Id, itemId, watchEventType, positionTicks, SyncSource.Webhook);
					}
				}

				log.Success = true;
				log.ProcessedAt = DateTime.UtcNow;
				}
			}
            else
            {
                log.Success = true;
                log.ProcessedAt = DateTime.UtcNow;
                _logger.LogDebug("Ignored webhook event type: {EventType}", eventType);
            }
        }
        catch (Exception ex)
        {
            log.Success = false;
            log.ErrorMessage = ex.Message;
            log.ProcessedAt = DateTime.UtcNow;
            _logger.LogError(ex, "Error processing webhook");
        }

        // Successful position and user-data payloads can arrive every second and have no
        // diagnostic value once applied. Failures are still retained for investigation.
        var isNoisySuccessfulEvent = log.Success
            && log.EventType is "PlaybackProgress" or "UserDataSaved";
        if (!isNoisySuccessfulEvent)
        {
            _context.WebhookEventLogs.Add(log);
            await _context.SaveChangesAsync();
        }

        return Ok();
    }
}
