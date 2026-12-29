using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;
using OpenScanner.Server.Services;
using Xunit;

namespace OpenScanner.Tests.Services;

/// <summary>The main AI server goes first; the extra ones take turns with what it has no room for.</summary>
public class AiServerPoolTests
{
    private const string Main = "http://main.test", A = "http://a.test", B = "http://b.test";
    private static readonly HashSet<string> None = new();

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly Clock _clock = new();

    private static IDatabase Db(params string[] extras) => DbWith(JsonSerializer.Serialize(extras));

    private static IDatabase DbWith(string? extrasJson)
    {
        var db = new Mock<IDatabase>();
        db.Setup(d => d.GetSettingAsync("RemoteTranscriptionUrl")).ReturnsAsync(Main + "/");
        db.Setup(d => d.GetSettingAsync("AiFeaturesEnabled")).ReturnsAsync("true");
        db.Setup(d => d.GetSettingAsync("TranscriptionThreads")).ReturnsAsync("1");
        db.Setup(d => d.GetSettingAsync("TranscriptionBackend")).ReturnsAsync("remote");
        db.Setup(d => d.GetSettingAsync(AiServerPool.ExtraServersSetting)).ReturnsAsync(extrasJson);
        return db.Object;
    }

    private static async Task<AiServerPool.Lease> Take(AiServerPool pool, AiWork work = AiWork.Transcription, IReadOnlySet<string>? tried = null) =>
        (await pool.AcquireAsync(work, 1, null, tried ?? None).WaitAsync(TimeSpan.FromSeconds(10)))!;

    [Fact]
    public async Task Main_IsUsedWheneverItIsFree()
    {
        var pool = new AiServerPool(Db(A, B));
        for (var i = 0; i < 3; i++)
        {
            using var lease = await Take(pool);
            Assert.Equal(Main, lease.Url);
        }
    }

    [Fact]
    public async Task Overflow_TakesTurnsOnTheExtras()
    {
        var pool = new AiServerPool(Db(A, B));
        using var main = await Take(pool);
        var used = new List<string>();
        for (var i = 0; i < 4; i++)
        {
            using var lease = await Take(pool);
            used.Add(lease.Url);
        }
        Assert.Equal([A, B, A, B], used);

        main.Dispose();
        using var next = await Take(pool);
        Assert.Equal(Main, next.Url);
    }

    [Fact]
    public async Task AllFull_WaitsForAFreeSlot()
    {
        var pool = new AiServerPool(Db(A));
        using var main = await Take(pool);
        using var extra = await Take(pool);
        var waiting = pool.AcquireAsync(AiWork.Transcription, 1, null, None);
        Assert.False(waiting.IsCompleted);
        // The other kind of work has its own slots.
        using var analysis = await Take(pool, AiWork.Analysis);
        Assert.Equal(Main, analysis.Url);

        extra.Dispose();
        using var got = await waiting.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(A, got!.Url);
    }

    [Fact]
    public async Task Waiting_CanBeCancelled()
    {
        var pool = new AiServerPool(Db());
        using var main = await Take(pool);
        using var cts = new CancellationTokenSource();
        var waiting = pool.AcquireAsync(AiWork.Transcription, 1, null, None, cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
    }

    [Fact]
    public async Task FailedServer_RestsThenComesBack()
    {
        var pool = new AiServerPool(Db(A), _clock);
        pool.ReportFailure(AiWork.Transcription, Main);
        using (var lease = await Take(pool)) Assert.Equal(A, lease.Url);
        using (var lease = await Take(pool, AiWork.Analysis)) Assert.Equal(Main, lease.Url);

        // With both resting, the main one is used anyway.
        pool.ReportFailure(AiWork.Transcription, A);
        using (var lease = await Take(pool)) Assert.Equal(Main, lease.Url);

        _clock.Now += AiServerPool.RestTime;
        using (var lease = await Take(pool)) Assert.Equal(Main, lease.Url);
    }

    [Fact]
    public async Task NoEligibleServer_IsNull()
    {
        var pool = new AiServerPool(Db(A));
        Assert.Null(await pool.AcquireAsync(AiWork.Analysis, 1, _ => Task.FromResult(false), None));
        Assert.Null(await pool.AcquireAsync(AiWork.Analysis, 1, null, new HashSet<string> { Main, A }));
        using var onlyA = await pool.AcquireAsync(AiWork.Analysis, 1, u => Task.FromResult(u == A), None);
        Assert.Equal(A, onlyA!.Url);
    }

    [Theory]
    [InlineData(null, new string[0])]
    [InlineData("not json", new string[0])]
    [InlineData("{\"a\":1}", new string[0])]
    [InlineData("""["", null, " http://a.test/ ", "/srv/x", "HTTP://MAIN.test", "http://b.test"]""", new[] { A, B })]
    public async Task Urls_SkipWhatCannotBeUsed(string? json, string[] extras) =>
        Assert.Equal(extras.Prepend(Main), await new AiServerPool(DbWith(json)).GetUrlsAsync());

    // ---- Transcription ----

    private static async Task<(string? Text, List<string> Hosts)> Transcribe(IDatabase db, Func<string, HttpResponseMessage> respond)
    {
        var http = new StubHttpHandler(r => respond(r.RequestUri!.Host));
        var client = new RemoteTranscriptionClient(http.Factory(), db, new ConfigurationBuilder().Build(), NullLogger<RemoteTranscriptionClient>.Instance);
        var wav = Path.GetTempFileName();
        try { return (await client.TranscribeAsync(wav, "", ""), http.Requests.Select(u => u.Host).ToList()); }
        finally { File.Delete(wav); }
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(null)]
    public async Task Transcribe_TriesTheNextServerWhenOneFails(HttpStatusCode? status)
    {
        var (text, hosts) = await Transcribe(Db(A), host => host != "main.test" ? StubHttpHandler.Json("""{"text":"Engine 1"}""")
            : status is { } code ? StubHttpHandler.Json("{}", code) : throw new HttpRequestException("down"));
        Assert.Equal("Engine 1", text);
        Assert.Equal(["main.test", "a.test"], hosts);
    }

    [Fact]
    public async Task Transcribe_SilenceIsAnAnswer()
    {
        var (text, hosts) = await Transcribe(Db(A), _ => StubHttpHandler.Json("""{"text":"[BLANK_AUDIO]"}"""));
        Assert.Null(text);
        Assert.Equal(["main.test"], hosts);
    }

    [Fact]
    public async Task Transcribe_AsksEachServerOnce()
    {
        var (text, hosts) = await Transcribe(Db(A), _ => StubHttpHandler.Json("{}", HttpStatusCode.InternalServerError));
        Assert.Null(text);
        Assert.Equal(["main.test", "a.test"], hosts);
    }

    [Theory]
    [InlineData("remote", 3)]
    [InlineData("local", 1)]
    public void Workers_CoverEveryServer(string backend, int expected)
    {
        var db = Db(A, B);
        Mock.Get(db).Setup(d => d.GetSettingAsync("TranscriptionBackend")).ReturnsAsync(backend);
        // An invalid model name keeps the local backend from downloading one.
        Mock.Get(db).Setup(d => d.GetSettingAsync("TranscriptionModel")).ReturnsAsync("no/such");
        var config = new ConfigurationBuilder().Build();
        var client = new RemoteTranscriptionClient(Mock.Of<IHttpClientFactory>(), db, config, NullLogger<RemoteTranscriptionClient>.Instance);
        using var service = new WhisperTranscriptionService(db, Mock.Of<ILogger<WhisperTranscriptionService>>(), config, client);
        Assert.Equal(expected, service.GetTargetThreadCount());
    }

    // ---- Analysis ----

    /// <summary>AI servers whose analyses finish only when told to.</summary>
    private sealed class Servers : HttpMessageHandler
    {
        public readonly HashSet<string> Analyzing = ["main.test", "a.test"];
        public readonly HashSet<string> Failing = [];
        public readonly ConcurrentQueue<(string Host, string Text)> Asked = new();
        public readonly SemaphoreSlim Arrived = new(0);
        public readonly SemaphoreSlim Finish = new(0);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var host = request.RequestUri!.Host;
            if (request.Method == HttpMethod.Get)
                return StubHttpHandler.Json(Analyzing.Contains(host) ? """{"paths":{"/transmission":{"post":{}}}}""" : """{"paths":{}}""");
            var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            Asked.Enqueue((host, body.RootElement.GetProperty("text").GetString()!));
            Arrived.Release();
            await Finish.WaitAsync(ct);
            return StubHttpHandler.Json("{}", Failing.Contains(host) ? HttpStatusCode.BadGateway : HttpStatusCode.OK);
        }

        public async Task Next() => Assert.True(await Arrived.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    private static (IncidentAnalysisService Service, Mock<ITranscriptionService> Transcription) Analysis(Servers servers, params string[] extras)
    {
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(servers, disposeHandler: false));
        var db = Db(extras);
        var client = new RemoteTranscriptionClient(factory.Object, db, new ConfigurationBuilder().Build(), NullLogger<RemoteTranscriptionClient>.Instance);
        var transcription = new Mock<ITranscriptionService>();
        return (new IncidentAnalysisService(transcription.Object, db, client, NullLogger<IncidentAnalysisService>.Instance), transcription);
    }

    private static CallLog Call(string channel, int second, string text) =>
        new($"{channel}{second}", $"2026-01-01T00:00:{second:00}.0000000Z", channel == "Fire" ? 154 : 155, channel, "", null, null, "x.raw", 4, text);

    [Fact]
    public async Task Analysis_RunsChannelsInParallelAndEachInOrder()
    {
        var servers = new Servers();
        var (service, transcription) = Analysis(servers, A);
        using (service)
        {
            await service.StartAsync(default);
            void Heard(CallLog log) => transcription.Raise(t => t.OnTranscriptionCompleted += null, log);

            Heard(Call("Fire", 1, "fire one"));
            await servers.Next();
            Heard(Call("Fire", 3, "fire three"));
            Heard(Call("Fire", 2, "fire two"));
            Heard(Call("Police", 4, "police four"));
            await servers.Next();
            Assert.Equal([("main.test", "fire one"), ("a.test", "police four")], servers.Asked);
            Assert.Equal(2, service.QueuedCount);

            servers.Finish.Release(4);
            await servers.Next();
            await servers.Next();
            Assert.Equal(["fire two", "fire three"], servers.Asked.Skip(2).Select(a => a.Text));
            await service.StopAsync(default);
        }
    }

    [Fact]
    public async Task Analysis_MovesOnWhenAServerFails()
    {
        var servers = new Servers();
        servers.Failing.Add("main.test");
        servers.Finish.Release(2);
        var (service, _) = Analysis(servers, A);
        using (service) Assert.NotNull(await service.AnalyzeAsync(Call("Fire", 1, "engine one"), default));
        Assert.Equal(["main.test", "a.test"], servers.Asked.Select(a => a.Host));
    }

    [Theory]
    [InlineData("main.test")]
    [InlineData("a.test")]
    public async Task Analysis_OnlyUsesServersThatOfferIt(string able)
    {
        var servers = new Servers();
        servers.Analyzing.RemoveWhere(h => h != able);
        servers.Finish.Release(1);
        var (service, _) = Analysis(servers, A);
        using (service) Assert.NotNull(await service.AnalyzeAsync(Call("Fire", 1, "engine one"), default));
        Assert.Equal([able], servers.Asked.Select(a => a.Host));
    }
}
