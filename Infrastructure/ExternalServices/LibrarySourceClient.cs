using System.Net;
using System.Text.Json;

namespace Jellywatch.Api.Infrastructure.ExternalServices;

/// <summary>Why a Seerr or Radarr server could not be read, as a code the web can explain.</summary>
public sealed class LibrarySourceException(string code) : Exception(code)
{
    public string Code { get; } = code;
}

public sealed record LibrarySourceTitle(int TmdbId, bool IsMovie, string? Title, int? Year, string? PosterUrl);

/// <summary>Reads the libraries of Seerr and Radarr. It never writes to them.</summary>
public sealed class LibrarySourceClient(IHttpClientFactory httpClientFactory)
{
    public const string Seerr = "seerr";
    public const string Radarr = "radarr";
    public const string HttpClientName = "LibrarySourceClient";

    private const int PageSize = 100;
    private const int MaxPages = 200;
    private const string PosterHost = "https://image.tmdb.org/t/p/";
    // Seerr: 1 unknown, 2 pending, 3 processing, 4 partially available, 5 available, 6 blocklisted, 7 deleted.
    private static readonly HashSet<int> SeerrLibraryStatuses = [2, 3, 4, 5];

    public static bool IsKnown(string kind) => kind is Seerr or Radarr;

    public async Task CheckAsync(string kind, string baseUrl, string apiKey, CancellationToken cancellationToken)
    {
        using var answer = await GetAsync(baseUrl, kind == Radarr ? "/api/v3/system/status" : "/api/v1/auth/me", apiKey, cancellationToken);
        var expected = kind == Radarr ? "version" : "id";
        if (answer.RootElement.ValueKind != JsonValueKind.Object || !answer.RootElement.TryGetProperty(expected, out _))
            throw new LibrarySourceException("not_this_service");
        if (kind == Radarr && Text(answer.RootElement, "appName") is { } name && !name.Equals("Radarr", StringComparison.OrdinalIgnoreCase))
            throw new LibrarySourceException("not_this_service");
    }

    public Task<List<LibrarySourceTitle>> GetTitlesAsync(string kind, string baseUrl, string apiKey, CancellationToken cancellationToken) =>
        kind == Radarr ? GetRadarrAsync(baseUrl, apiKey, cancellationToken) : GetSeerrAsync(baseUrl, apiKey, cancellationToken);

    /// <summary>Seerr lists ids only, so the name and the poster of each title are asked for separately.</summary>
    public async Task<LibrarySourceTitle?> DescribeAsync(string baseUrl, string apiKey, int tmdbId, bool isMovie, string language, CancellationToken cancellationToken)
    {
        try
        {
            using var answer = await GetAsync(baseUrl, $"/api/v1/{(isMovie ? "movie" : "tv")}/{tmdbId}?language={Uri.EscapeDataString(language)}", apiKey, cancellationToken);
            var item = answer.RootElement;
            return new LibrarySourceTitle(tmdbId, isMovie, Text(item, isMovie ? "title" : "name"),
                Year(Text(item, isMovie ? "releaseDate" : "firstAirDate")), Poster(Text(item, "posterPath")));
        }
        catch (LibrarySourceException)
        {
            return null;
        }
    }

    private async Task<List<LibrarySourceTitle>> GetRadarrAsync(string baseUrl, string apiKey, CancellationToken cancellationToken)
    {
        using var answer = await GetAsync(baseUrl, "/api/v3/movie", apiKey, cancellationToken);
        if (answer.RootElement.ValueKind != JsonValueKind.Array) throw new LibrarySourceException("not_this_service");
        return answer.RootElement.EnumerateArray()
            .Where(movie => Number(movie, "tmdbId") > 0)
            .Select(movie => new LibrarySourceTitle(Number(movie, "tmdbId"), true, Text(movie, "title"),
                Number(movie, "year") is > 0 and var year ? year : null, RadarrPoster(movie)))
            .ToList();
    }

    private async Task<List<LibrarySourceTitle>> GetSeerrAsync(string baseUrl, string apiKey, CancellationToken cancellationToken)
    {
        var titles = new List<LibrarySourceTitle>();
        for (var page = 0; page < MaxPages; page++)
        {
            using var answer = await GetAsync(baseUrl, $"/api/v1/media?take={PageSize}&skip={page * PageSize}", apiKey, cancellationToken);
            if (answer.RootElement.ValueKind != JsonValueKind.Object
                || !answer.RootElement.TryGetProperty("results", out var results)
                || results.ValueKind != JsonValueKind.Array)
                throw new LibrarySourceException("not_this_service");
            foreach (var media in results.EnumerateArray())
            {
                // A title can be in the library only in its 4K version.
                var inLibrary = SeerrLibraryStatuses.Contains(Number(media, "status")) || SeerrLibraryStatuses.Contains(Number(media, "status4k"));
                if (inLibrary && Number(media, "tmdbId") is > 0 and var tmdbId)
                    titles.Add(new LibrarySourceTitle(tmdbId, Text(media, "mediaType") == "movie", null, null, null));
            }
            if (results.GetArrayLength() < PageSize) break;
        }
        return titles;
    }

    private async Task<JsonDocument> GetAsync(string baseUrl, string path, string apiKey, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, baseUrl + path);
        if (!request.Headers.TryAddWithoutValidation("X-Api-Key", apiKey)) throw new LibrarySourceException("invalid_key");
        try
        {
            using var client = httpClientFactory.CreateClient(HttpClientName);
            using var response = await client.SendAsync(request, cancellationToken);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) throw new LibrarySourceException("invalid_key");
            if ((int)response.StatusCode >= 500) throw new LibrarySourceException("unreachable");
            if (!response.IsSuccessStatusCode) throw new LibrarySourceException("not_this_service");
            await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
            return await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken);
        }
        catch (JsonException)
        {
            throw new LibrarySourceException("not_this_service");
        }
        catch (Exception exception) when (exception is HttpRequestException or FormatException
            || (exception is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new LibrarySourceException("unreachable");
        }
    }

    private static string? RadarrPoster(JsonElement movie)
    {
        if (!movie.TryGetProperty("images", out var images) || images.ValueKind != JsonValueKind.Array) return null;
        var poster = images.EnumerateArray().FirstOrDefault(image => Text(image, "coverType") == "poster");
        var url = poster.ValueKind == JsonValueKind.Object ? Text(poster, "remoteUrl") : null;
        return url?.StartsWith(PosterHost, StringComparison.Ordinal) == true ? Poster(url[url.LastIndexOf('/')..]) : null;
    }

    private static string? Poster(string? path) => string.IsNullOrWhiteSpace(path) ? null : $"{PosterHost}w185{path}";

    private static int? Year(string? date) => date?.Length >= 4 && int.TryParse(date[..4], out var year) ? year : null;

    private static string? Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int Number(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : 0;
}
