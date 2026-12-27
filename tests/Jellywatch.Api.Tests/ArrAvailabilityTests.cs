using System.Net;
using System.Text;
using Jellywatch.Api.Configuration;
using Jellywatch.Api.Infrastructure.ExternalServices;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Jellywatch.Api.Tests;

public sealed class ArrAvailabilityTests
{
    private const string WholeSonarrLibrary = """
        [
          { "title": "Another series", "tvdbId": 10, "tmdbId": 20, "monitored": true,
            "statistics": { "episodeFileCount": 90, "totalEpisodeCount": 98, "sizeOnDisk": 1048576 } },
          { "title": "Wanted series", "tvdbId": 11, "tmdbId": 21, "monitored": false,
            "statistics": { "episodeFileCount": 16, "totalEpisodeCount": 16, "sizeOnDisk": 2097152 } }
        ]
        """;

    [Fact]
    public async Task SeriesMissingFromSonarrIsNotConfusedWithTheFirstOneInTheLibrary()
    {
        var client = Sonarr(WholeSonarrLibrary);

        Assert.Null(await client.GetSeriesStatusByTmdbAsync(999));
        Assert.Null(await client.GetSeriesStatusAsync(999));
    }

    [Fact]
    public async Task SeriesIsMatchedByItsOwnId()
    {
        var status = await Sonarr(WholeSonarrLibrary).GetSeriesStatusByTmdbAsync(21);

        Assert.Equal("Wanted series", status?.Title);
        Assert.Equal(16, status?.EpisodeFileCount);
        Assert.Equal(16, status?.TotalEpisodeCount);
        Assert.Equal(2, status?.SizeOnDisk);
    }

    [Fact]
    public async Task MovieMissingFromRadarrIsNotConfusedWithAnotherOne()
    {
        var client = new RadarrApiClient(
            new Factory("""[{ "title": "Another movie", "tmdbId": 5, "hasFile": true }]"""),
            Options.Create(new RadarrSettings { BaseUrl = "https://radarr.test" }),
            NullLogger<RadarrApiClient>.Instance);

        Assert.Null(await client.GetMovieStatusAsync(6));
        Assert.True((await client.GetMovieStatusAsync(5))?.HasFile);
    }

    private static SonarrApiClient Sonarr(string json) => new(
        new Factory(json),
        Options.Create(new SonarrSettings { BaseUrl = "https://sonarr.test" }),
        NullLogger<SonarrApiClient>.Instance);

    private sealed class Factory(string json) : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            });
    }
}
