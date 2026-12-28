using System.Net;
using System.Text;
using Jellywatch.Api.Application.Services;
using Jellywatch.Api.Contracts;
using Jellywatch.Api.Domain.Entities;
using Jellywatch.Api.Domain.Enums;
using Jellywatch.Api.Infrastructure.ExternalServices;
using Jellywatch.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Xunit;

namespace Jellywatch.Api.Tests;

public sealed class LibraryImportServiceTests : IAsyncLifetime
{
    private const string Key = "secret-key";
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly Servers _servers = new();
    private readonly EphemeralDataProtectionProvider _protection = new();
    private JellywatchDbContext _db = null!;
    private Profile _profile = null!;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _db = new JellywatchDbContext(new DbContextOptionsBuilder<JellywatchDbContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();
        var user = new User { Username = "owner", JellyfinUserId = "jf-owner", IsAdmin = true };
        _db.Users.Add(user);
        await _db.SaveChangesAsync();
        _db.Profiles.Add(_profile = new Profile { UserId = user.Id, DisplayName = "Main", JellyfinUserId = "jf-owner" });
        await _db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private LibraryImportService Service(IDataProtectionProvider? protection = null) =>
        new(_db, new LibrarySourceClient(_servers), protection ?? _protection, new MemoryCache(new MemoryCacheOptions()));

    private Task<Application.ServiceResult<LibrarySourceDto>> ConnectAsync(string kind, string? url = null, string key = Key) =>
        Service().ConnectAsync(kind, new ConnectLibrarySourceDto(url ?? $"http://{kind}.test/", key), default);

    private async Task<MediaItem> StoreAsync(string title, MediaType type, int tmdbId, bool added)
    {
        var item = new MediaItem { Title = title, MediaType = type, TmdbId = tmdbId };
        _db.MediaItems.Add(item);
        await _db.SaveChangesAsync();
        if (added) _db.ProfileWatchStates.Add(new ProfileWatchState { ProfileId = _profile.Id, MediaItemId = item.Id });
        await _db.SaveChangesAsync();
        return item;
    }

    [Fact]
    public async Task Titles_of_both_servers_are_joined_and_split_by_what_the_profile_already_has()
    {
        await ConnectAsync("radarr");
        await ConnectAsync("seerr");
        await StoreAsync("Stored film", MediaType.Movie, 1, added: true);
        await StoreAsync("Film of another profile", MediaType.Movie, 2, added: false);
        var blocked = await StoreAsync("Blocked film", MediaType.Movie, 3, added: false);
        _db.ProfileMediaBlocks.Add(new ProfileMediaBlock { ProfileId = _profile.Id, MediaItemId = blocked.Id });
        await _db.SaveChangesAsync();

        var result = (await Service().CompareAsync(_profile.Id, "es", default)).Data!;

        Assert.All(result.Sources, source => Assert.Null(source.Error));
        Assert.Equal(1, result.Blocked);
        var stored = Assert.Single(result.Items, item => item.Added);
        Assert.Equal((1, "movie", "Stored film"), (stored.TmdbId, stored.Type, stored.Title));
        Assert.Equal(["radarr", "seerr"], stored.Sources);
        Assert.Equal("https://image.tmdb.org/t/p/w185/one.jpg", stored.PosterUrl);
        Assert.False(Assert.Single(result.Items, item => item.Title == "Film of another profile").Added);
        // The same number is a film in one list and a series in the other: they are different titles.
        var series = Assert.Single(result.Items, item => item.Type == "series");
        Assert.Equal((1, "Serie 1", 2020, false), (series.TmdbId, series.Title, series.Year!.Value, series.Added));
        // Unknown, blocklisted and deleted titles are not in the Seerr library.
        Assert.DoesNotContain(result.Items, item => item.TmdbId is 90 or 91 or 92);
    }

    [Fact]
    public async Task The_key_is_checked_stored_encrypted_and_never_returned()
    {
        Assert.Equal("invalid_key", (await ConnectAsync("radarr", key: "wrong")).Error);
        Assert.Equal("invalid_address", (await ConnectAsync("radarr", "ftp://radarr.test")).Error);
        Assert.Equal("not_this_service", (await ConnectAsync("radarr", "http://seerr.test")).Error);
        Assert.Equal("unreachable", (await ConnectAsync("radarr", "http://down.test")).Error);
        Assert.Equal(404, (await ConnectAsync("other")).StatusCode);
        Assert.Empty(await _db.LibrarySources.ToListAsync());

        Assert.True((await ConnectAsync("radarr")).Success);

        var stored = await _db.LibrarySources.AsNoTracking().SingleAsync();
        Assert.Equal("http://radarr.test", stored.BaseUrl);
        Assert.DoesNotContain(Key, stored.ProtectedApiKey);
        Assert.DoesNotContain(typeof(LibrarySourceDto).GetProperties(), property => property.Name.Contains("Key"));

        await Service().DisconnectAsync("radarr", default);
        Assert.Empty(await Service().ListAsync(default));
    }

    [Fact]
    public async Task A_server_that_fails_does_not_hide_the_other_one()
    {
        await ConnectAsync("radarr");
        await ConnectAsync("seerr");
        _servers.Down = "seerr.test";

        var result = (await Service().CompareAsync(_profile.Id, "es", default)).Data!;

        Assert.Equal("unreachable", result.Sources.Single(source => source.Kind == "seerr").Error);
        Assert.Equal(4, result.Items.Count);

        var otherKeys = (await Service(new EphemeralDataProtectionProvider()).CompareAsync(_profile.Id, "es", default)).Data!;
        Assert.All(otherKeys.Sources, source => Assert.Equal("reconnect", source.Error));
    }

    [Fact]
    public async Task Every_page_of_seerr_is_read()
    {
        await ConnectAsync("seerr");
        _servers.SeerrFilms = 230;

        var result = (await Service().CompareAsync(_profile.Id, "en", default)).Data!;

        Assert.Equal(230, result.Items.Count);
        Assert.All(result.Items, item => Assert.NotNull(item.Title));
    }

    private sealed class Servers : HttpMessageHandler, IHttpClientFactory
    {
        public string? Down { get; set; }
        public int SeerrFilms { get; set; }

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            if (uri.Host == "down.test" || uri.Host == Down) throw new HttpRequestException("down");
            Assert.Equal(HttpMethod.Get, request.Method);
            if (request.Headers.GetValues("X-Api-Key").Single() != Key) return Json("{}", HttpStatusCode.Unauthorized);
            return (uri.Host, uri.AbsolutePath) switch
            {
                ("radarr.test", "/api/v3/system/status") => Json("""{ "appName": "Radarr", "version": "5" }"""),
                ("radarr.test", "/api/v3/movie") => Json("""
                    [
                      { "title": "Film 1", "year": 2001, "tmdbId": 1, "images": [{ "coverType": "poster", "remoteUrl": "https://image.tmdb.org/t/p/original/one.jpg" }] },
                      { "title": "Film 2", "year": 2002, "tmdbId": 2, "images": [{ "coverType": "poster", "remoteUrl": "https://elsewhere.test/two.jpg" }] },
                      { "title": "Film 3", "year": 2003, "tmdbId": 3, "images": [] },
                      { "title": "Film 4", "year": 0, "tmdbId": 4 },
                      { "title": "Without id", "tmdbId": 0 }
                    ]
                    """),
                ("seerr.test", "/api/v1/auth/me") => Json("""{ "id": 1 }"""),
                ("seerr.test", "/api/v1/media") => Json(Media(uri.Query)),
                ("seerr.test", var path) when path.StartsWith("/api/v1/tv/") => Json($$"""{ "name": "Serie {{path[11..]}}", "firstAirDate": "2020-05-01", "posterPath": "/tv.jpg" }"""),
                ("seerr.test", var path) when path.StartsWith("/api/v1/movie/") => Json($$"""{ "title": "Film {{path[14..]}}", "releaseDate": "2019-05-01" }"""),
                _ => Json("not found", HttpStatusCode.NotFound),
            };
        }

        private string Media(string query)
        {
            if (SeerrFilms == 0)
                return """
                    { "pageInfo": { "pages": 1 }, "results": [
                      { "mediaType": "movie", "tmdbId": 1, "status": 5 }, { "mediaType": "tv", "tmdbId": 1, "status": 4 },
                      { "mediaType": "movie", "tmdbId": 90, "status": 1 }, { "mediaType": "movie", "tmdbId": 91, "status": 6 }, { "mediaType": "movie", "tmdbId": 92, "status": 7 } ] }
                    """;
            var skip = int.Parse(query[(query.IndexOf("skip=", StringComparison.Ordinal) + 5)..]);
            var films = Enumerable.Range(1000 + skip, Math.Clamp(SeerrFilms - skip, 0, 100)).Select(id => $$"""{ "mediaType": "movie", "tmdbId": {{id}}, "status": 3 }""");
            return $$"""{ "results": [{{string.Join(',', films)}}] }""";
        }

        private static Task<HttpResponseMessage> Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
    }
}
