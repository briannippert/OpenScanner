using System.Net;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Services;
using Xunit;

namespace OpenScanner.Tests.Services;

public class UpdateServiceTests
{
    [Theory]
    // Newer release available (the pi5 case: running 0.1.242, released v0.1.244).
    [InlineData("0.1.242", "v0.1.244", true)]
    [InlineData("0.1.242", "0.1.243", true)]
    [InlineData("0.1.9", "v0.1.10", true)]
    [InlineData("1.0.0", "v1.0.1", true)]
    // Up to date or ahead → not available.
    [InlineData("0.1.244", "v0.1.244", false)]
    [InlineData("0.1.245", "v0.1.244", false)]
    // Build metadata / prerelease suffixes are ignored.
    [InlineData("0.1.242+abc123", "v0.1.244", true)]
    [InlineData("0.1.244+abc123", "v0.1.244", false)]
    // Missing/garbage inputs → not available.
    [InlineData("", "v0.1.244", false)]
    [InlineData("0.1.244", "", false)]
    public void IsNewerRelease_ComparesVersions(string current, string latestTag, bool expected)
    {
        Assert.Equal(expected, UpdateService.IsNewerRelease(current, latestTag));
    }

    [Theory]
    [InlineData(true, Architecture.Arm64, "openscanner-linux-arm64.tar.gz")]
    [InlineData(true, Architecture.X64, "openscanner-linux-x64.tar.gz")]
    // No artifact is published for 32-bit ARM or for non-Linux hosts.
    [InlineData(true, Architecture.Arm, null)]
    [InlineData(false, Architecture.Arm64, null)]
    [InlineData(false, Architecture.X64, null)]
    public void AssetNameFor_MapsPlatformToArtifact(bool isLinux, Architecture arch, string? expected)
    {
        Assert.Equal(expected, UpdateService.AssetNameFor(isLinux, arch));
    }

    private const string HashA = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private const string HashB = "fedcba9876543210fedcba9876543210fedcba9876543210fedcba9876543210";

    [Fact]
    public void FindChecksum_FindsTheNamedFile()
    {
        var sums = $"{HashA}  openscanner-linux-arm64.tar.gz\n{HashB}  openscanner-linux-x64.tar.gz\n";
        Assert.Equal(HashA, UpdateService.FindChecksum(sums, "openscanner-linux-arm64.tar.gz"));
        Assert.Equal(HashB, UpdateService.FindChecksum(sums, "openscanner-linux-x64.tar.gz"));
    }

    [Fact]
    public void FindChecksum_HandlesBinaryMarkerCrlfAndUppercase()
    {
        var sums = $"{HashA.ToUpperInvariant()} *openscanner-linux-x64.tar.gz\r\n";
        Assert.Equal(HashA, UpdateService.FindChecksum(sums, "openscanner-linux-x64.tar.gz"));
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    // Listed under a different name — a suffix match must not count.
    [InlineData(HashA + "  not-openscanner-linux-x64.tar.gz")]
    // Truncated or non-hex digests are rejected rather than trusted.
    [InlineData("0123abcd  openscanner-linux-x64.tar.gz")]
    [InlineData("zz23456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef  openscanner-linux-x64.tar.gz")]
    public void FindChecksum_ReturnsNullWhenMissingOrMalformed(string? sums)
    {
        Assert.Null(UpdateService.FindChecksum(sums, "openscanner-linux-x64.tar.gz"));
    }

    [Fact]
    public void ParseRelease_ReadsTagAndAssets()
    {
        const string json = """
        {
          "tag_name": "v0.1.300",
          "name": "Release 0.1.300",
          "body": "notes",
          "html_url": "https://github.com/briannippert/OpenScanner/releases/tag/v0.1.300",
          "assets": [
            { "name": "SHA256SUMS", "browser_download_url": "https://example.test/SHA256SUMS" },
            { "name": "openscanner-linux-arm64.tar.gz", "browser_download_url": "https://example.test/arm64" }
          ]
        }
        """;
        var release = UpdateService.ParseRelease(json);

        Assert.Equal("v0.1.300", release.Tag);
        Assert.Equal("Release 0.1.300", release.Name);
        Assert.Equal("notes", release.Notes);
        Assert.Equal("https://example.test/arm64", release.Assets["openscanner-linux-arm64.tar.gz"]);
        Assert.True(release.Assets.ContainsKey("SHA256SUMS"));
        Assert.False(release.Assets.ContainsKey("openscanner-linux-x64.tar.gz"));
    }

    [Fact]
    public void ParseRelease_ToleratesAReleaseWithNoAssets()
    {
        // Every release before the artifact pipeline looks like this.
        var release = UpdateService.ParseRelease("""{ "tag_name": "v0.1.271", "assets": [] }""");

        Assert.Equal("v0.1.271", release.Tag);
        Assert.Empty(release.Assets);
    }

    // ---- Release trains ----

    private static UpdateService.ReleaseInfo Rel(string tag, bool prerelease = false, bool draft = false) =>
        new(tag, null, null, null, new Dictionary<string, string>(), prerelease, draft);

    [Theory]
    [InlineData("beta", "beta")]
    [InlineData(" BETA ", "beta")]
    [InlineData("stable", "stable")]
    [InlineData(null, "stable")]
    [InlineData("nightly", "stable")]
    public void NormalizeChannel_AnythingButBetaIsStable(string? channel, string expected) =>
        Assert.Equal(expected, UpdateService.NormalizeChannel(channel));

    [Fact]
    public void PickBetaRelease_TakesTheNewestMainBuildPromotedOrNot()
    {
        var picked = UpdateService.PickBetaRelease(new[]
        {
            Rel("v0.1.300"),                          // stable
            Rel("v0.1.302", prerelease: true),        // beta, not promoted yet
            Rel("v0.1.301"),
            Rel("v0.1.303-g1a2b3c4", prerelease: true), // a test run from another branch
            Rel("v0.1.304", draft: true),
        });
        Assert.Equal("v0.1.302", picked!.Tag);

        // Once the beta is promoted, the beta train keeps following it.
        Assert.Equal("v0.1.302", UpdateService.PickBetaRelease(new[] { Rel("v0.1.302"), Rel("v0.1.301") })!.Tag);
        Assert.Null(UpdateService.PickBetaRelease(new[] { Rel("v0.1.303-gabc", prerelease: true) }));
    }

    [Fact]
    public void ParseReleases_ReadsThePrereleaseAndDraftFlags()
    {
        var releases = UpdateService.ParseReleases("""
            [{ "tag_name": "v0.1.302", "prerelease": true, "draft": false, "assets": [] },
             { "tag_name": "v0.1.301", "prerelease": false, "assets": [] }]
            """);
        Assert.Equal(2, releases.Count);
        Assert.True(releases[0].Prerelease);
        Assert.False(releases[1].Prerelease);
        Assert.False(releases[1].Draft);
        Assert.Empty(UpdateService.ParseReleases("{}"));
    }

    private sealed class GitHubHandler : HttpMessageHandler
    {
        public List<string> Paths { get; } = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            Paths.Add(path);
            var body = path.EndsWith("/releases/latest")
                ? """{ "tag_name": "v0.1.300", "prerelease": false, "assets": [] }"""
                : """[{ "tag_name": "v0.1.302", "prerelease": true, "assets": [] }, { "tag_name": "v0.1.300", "assets": [] }]""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }

    private static UpdateService CreateService(GitHubHandler handler, Dictionary<string, string?> settings)
    {
        var db = new Mock<IDatabase>();
        db.Setup(d => d.GetSettingAsync(It.IsAny<string>())).ReturnsAsync((string k) => settings.GetValueOrDefault(k));
        db.Setup(d => d.SetSettingAsync(It.IsAny<string>(), It.IsAny<string>()))
            .Callback<string, string>((k, v) => settings[k] = v).Returns(Task.CompletedTask);
        var support = new Mock<ISupportService>();
        support.Setup(s => s.GetVersionInfo()).Returns(new Dictionary<string, string> { ["Version"] = "0.1.299", ["Commit"] = "abc" });
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(handler, disposeHandler: false));
        var broadcaster = new WebSocketBroadcaster(Mock.Of<IRadioSource>(), NullLogger<WebSocketBroadcaster>.Instance);
        return new UpdateService(NullLogger<UpdateService>.Instance, broadcaster, support.Object, factory.Object,
            new ConfigurationBuilder().Build(), db.Object);
    }

    [Fact]
    public async Task Check_StableFollowsReleasesLatest()
    {
        var handler = new GitHubHandler();
        var status = await CreateService(handler, new()).CheckAsync(force: true);

        Assert.Equal("stable", status.Channel);
        Assert.Equal("v0.1.300", status.LatestTag);
        Assert.False(status.LatestIsPrerelease);
        Assert.Equal("/repos/briannippert/OpenScanner/releases/latest", Assert.Single(handler.Paths));
    }

    [Fact]
    public async Task Check_BetaFollowsTheNewestPrerelease()
    {
        var handler = new GitHubHandler();
        var status = await CreateService(handler, new() { ["UpdateChannel"] = "beta" }).CheckAsync(force: true);

        Assert.Equal("beta", status.Channel);
        Assert.Equal("v0.1.302", status.LatestTag);
        Assert.True(status.LatestIsPrerelease);
        Assert.Equal("/repos/briannippert/OpenScanner/releases", Assert.Single(handler.Paths));
    }

    [Fact]
    public async Task SetChannel_SavesItAndChecksThatTrain()
    {
        var handler = new GitHubHandler();
        var settings = new Dictionary<string, string?>();
        var service = CreateService(handler, settings);

        var status = await service.SetChannelAsync("beta");
        Assert.Equal("beta", settings["UpdateChannel"]);
        Assert.Equal("v0.1.302", status.LatestTag);

        status = await service.SetChannelAsync("stable");
        Assert.Equal("stable", settings["UpdateChannel"]);
        Assert.Equal("v0.1.300", status.LatestTag);
        Assert.Equal("stable", service.GetStatus().Channel);
    }
}
