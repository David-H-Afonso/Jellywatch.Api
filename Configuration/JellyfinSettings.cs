namespace Jellywatch.Api.Configuration;

public class JellyfinSettings
{
    public const string SectionName = "JellyfinSettings";

    public string BaseUrl { get; set; } = string.Empty;
    /// <summary>When set, the only servers people can sign in with. Never exposed by the API.</summary>
    public List<string> AllowedUrls { get; set; } = new();
    public string? ApiKey { get; set; }
    public string? WebhookSecret { get; set; }
    public int PollingIntervalMinutes { get; set; } = 60;
    public bool PollingEnabled { get; set; } = true;
}
