namespace Jellywatch.Api.Domain.Entities;

/// <summary>A Seerr or Radarr server an administrator connected to add its titles to the library.</summary>
public class LibrarySource
{
    public string Kind { get; set; } = string.Empty;
    public string BaseUrl { get; set; } = string.Empty;
    public string ProtectedApiKey { get; set; } = string.Empty;
    public DateTime ConnectedAt { get; set; }
}
