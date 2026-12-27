namespace Jellywatch.Api.Application.Services;

public static class JellyfinServerPolicy
{
    /// <summary>Scheme, host, port and path in one comparable form, or null when it is not a plain http(s) address.</summary>
    public static string? Normalize(string? url)
    {
        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return null;
        if (uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0) return null;
        return uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
    }

    public static HashSet<string> NormalizeAll(IEnumerable<string> urls) =>
        urls.Select(Normalize).OfType<string>().ToHashSet(StringComparer.Ordinal);
}
