using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using OpenScanner.Server;
using Xunit;

namespace OpenScanner.Tests;

public class SameOriginTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public SameOriginTests(WebApplicationFactory<Program> factory) => _factory = factory;

    [Theory]
    [InlineData("pi.local", null, true)]
    [InlineData("pi.local", "http://pi.local", true)]
    [InlineData("pi.local", "https://pi.local", true)]
    [InlineData("pi.local", "http://PI.local:80", true)]
    [InlineData("pi.local", "http://pi.local/", true)] // the phone apps send the server URL as it was typed
    [InlineData("pi.local:5212", "http://pi.local:5212", true)]
    [InlineData("[fd00::1]:5212", "http://[fd00::1]:5212", true)]
    [InlineData("pi.local:5212", "http://pi.local", false)]
    [InlineData("pi.local", "http://pi.local:8080", false)]
    [InlineData("pi.local", "https://evil.example", false)]
    [InlineData("pi.local", "https://pi.local.evil.example", false)]
    [InlineData("pi.local", "null", false)]
    [InlineData("pi.local", "https://wall.example", true)]
    public void OnlyTheAppsOwnOriginAndListedOnesAreAllowed(string host, string? origin, bool allowed)
    {
        Assert.Equal(allowed, SameOriginGuard.IsAllowed(Request(host, origin), ["https://wall.example"]));
    }

    [Theory]
    [InlineData("X-Forwarded-Host", "radio.example", true)]
    [InlineData("X-Forwarded-Host", "other.example", false)]
    [InlineData("Sec-Fetch-Site", "same-origin", true)]
    [InlineData("Sec-Fetch-Site", "cross-site", false)]
    [InlineData("Sec-Fetch-Site", "same-site", false)]
    public void WorksBehindAProxyThatRewritesTheHost(string header, string value, bool allowed)
    {
        var request = Request("127.0.0.1:5212", "https://radio.example");
        request.Headers[header] = value;
        Assert.Equal(allowed, SameOriginGuard.IsAllowed(request, []));
    }

    [Theory]
    [InlineData("https://evil.example", HttpStatusCode.Forbidden)]
    [InlineData("http://localhost", HttpStatusCode.OK)]
    public async Task ApiRefusesOtherWebsites(string origin, HttpStatusCode expected)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/channels");
        request.Headers.Add("Origin", origin);
        var response = await _factory.CreateClient().SendAsync(request);
        Assert.Equal(expected, response.StatusCode);
        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task WebSocketsRefuseOtherWebsites()
    {
        var client = _factory.Server.CreateWebSocketClient();
        client.ConfigureRequest = r => r.Headers.Origin = "https://evil.example";
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => client.ConnectAsync(new Uri("ws://localhost/ws/control"), CancellationToken.None));
        Assert.Contains("403", error.Message);

        client.ConfigureRequest = r => r.Headers.Origin = "http://localhost";
        using var socket = await client.ConnectAsync(new Uri("ws://localhost/ws/control"), CancellationToken.None);
    }

    [Fact]
    public async Task ListedOriginsPassPreflight()
    {
        using var factory = _factory.WithWebHostBuilder(b => b.UseSetting("AllowedOrigins:0", "https://wall.example/"));
        var request = new HttpRequestMessage(HttpMethod.Options, "/api/channels/1");
        request.Headers.Add("Origin", "https://wall.example");
        request.Headers.Add("Access-Control-Request-Method", "DELETE");
        var response = await factory.CreateClient().SendAsync(request);
        Assert.Equal("https://wall.example", Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
    }

    private static HttpRequest Request(string host, string? origin)
    {
        var request = new DefaultHttpContext().Request;
        request.Host = new HostString(host);
        if (origin != null) request.Headers.Origin = origin;
        return request;
    }
}
