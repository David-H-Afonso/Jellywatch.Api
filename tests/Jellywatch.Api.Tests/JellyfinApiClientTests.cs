using System.Net;
using System.Text;
using Jellywatch.Api.Configuration;
using Jellywatch.Api.Infrastructure.ExternalServices;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Jellywatch.Api.Tests;

public sealed class JellyfinApiClientTests
{
    [Fact]
    public async Task IsAvailableAsync_UsesModernMediaBrowserAuthorizationWithApiKey()
    {
        HttpRequestMessage? capturedRequest = null;
        var client = CreateClient(
            request =>
            {
                capturedRequest = request;
                return JsonResponse("{}");
            },
            apiKey: "api-key");

        var available = await client.IsAvailableAsync();

        Assert.True(available);
        Assert.Equal("/System/Info", capturedRequest?.RequestUri?.AbsolutePath);
        AssertModernAuthorization(capturedRequest, "api-key");
    }

    [Fact]
    public async Task AuthenticateAsync_UsesModernMediaBrowserAuthorization()
    {
        HttpRequestMessage? capturedRequest = null;
        var client = CreateClient(
            request =>
            {
                capturedRequest = request;
                return JsonResponse("""
                    {
                      "User": {
                        "Id": "user-id",
                        "Name": "David",
                        "Policy": { "IsAdministrator": true }
                      },
                      "AccessToken": "access-token"
                    }
                    """);
            });

        var result = await client.AuthenticateAsync("https://jellyfin.test", "David", "password");

        Assert.NotNull(result);
        AssertModernAuthorization(capturedRequest, expectedToken: null);
    }

    [Fact]
    public async Task GetItemAsync_UsesModernMediaBrowserAuthorizationWithApiKey()
    {
        HttpRequestMessage? capturedRequest = null;
        var client = CreateClient(
            request =>
            {
                capturedRequest = request;
                return JsonResponse("""{ "Id": "item-id", "Name": "Episode" }""");
            },
            apiKey: "api-key");

        var result = await client.GetItemAsync("item-id", "user-id");

        Assert.NotNull(result);
        AssertModernAuthorization(capturedRequest, "api-key");
    }

    private static JellyfinApiClient CreateClient(
        Func<HttpRequestMessage, HttpResponseMessage> responseFactory,
        string? apiKey = null)
    {
        var httpClient = new HttpClient(new DelegateHandler(responseFactory));
        var factory = new TestHttpClientFactory(httpClient);
        var settings = Options.Create(new JellyfinSettings
        {
            BaseUrl = "https://jellyfin.test",
            ApiKey = apiKey,
        });

        return new JellyfinApiClient(factory, settings, NullLogger<JellyfinApiClient>.Instance);
    }

    private static void AssertModernAuthorization(HttpRequestMessage? request, string? expectedToken)
    {
        Assert.NotNull(request);
        Assert.Equal("MediaBrowser", request.Headers.Authorization?.Scheme);
        Assert.Contains("Client=\"Jellywatch\"", request.Headers.Authorization?.Parameter);
        Assert.Contains("DeviceId=\"jellywatch-api\"", request.Headers.Authorization?.Parameter);

        if (expectedToken is null)
            Assert.DoesNotContain("Token=", request.Headers.Authorization?.Parameter);
        else
            Assert.Contains($"Token=\"{expectedToken}\"", request.Headers.Authorization?.Parameter);

        Assert.False(request.Headers.Contains("X-Emby-Authorization"));
        Assert.False(request.Headers.Contains("X-Emby-Token"));
    }

    private static HttpResponseMessage JsonResponse(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json"),
    };

    private sealed class TestHttpClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed class DelegateHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFactory)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) => Task.FromResult(responseFactory(request));
    }
}
