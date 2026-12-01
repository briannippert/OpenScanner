using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using OpenScanner.Server.Audio;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;
using OpenScanner.Server.Services;
using Xunit;

namespace OpenScanner.Tests.Audio;

/// <summary>Heap measurements are process-wide, so these tests must not overlap with others.</summary>
[CollectionDefinition(nameof(StalledClientCollection), DisableParallelization = true)]
public class StalledClientCollection { }

/// <summary>
/// A client that stays connected but stops reading (a sleeping laptop, a suspended phone tab)
/// must not make the server hold on to everything broadcast after it stalled.
/// </summary>
[Collection(nameof(StalledClientCollection))]
public class WebSocketBroadcasterStalledClientTests
{
    /// <summary>A WebSocket whose sends never complete and which ignores cancellation.</summary>
    private sealed class StalledWebSocket : WebSocket
    {
        private readonly TaskCompletionSource<WebSocketReceiveResult> _receive = new();
        private readonly TaskCompletionSource _send = new();
        private volatile WebSocketState _state = WebSocketState.Open;

        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;
        public override WebSocketState State => _state;
        public override string? SubProtocol => null;

        public override void Abort() => _state = WebSocketState.Aborted;
        public override void Dispose() { }

        public override Task CloseAsync(WebSocketCloseStatus s, string? d, CancellationToken t) => Task.CompletedTask;
        public override Task CloseOutputAsync(WebSocketCloseStatus s, string? d, CancellationToken t) => Task.CompletedTask;

        public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken token)
            => _receive.Task;

        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType type, bool end, CancellationToken token)
            => _send.Task;
    }

    /// <summary>A client that reads everything straight away.</summary>
    private sealed class HealthyWebSocket : WebSocket
    {
        private readonly TaskCompletionSource<WebSocketReceiveResult> _receive = new();
        private volatile WebSocketState _state = WebSocketState.Open;
        private int _sent;
        public int SentCount => Volatile.Read(ref _sent);

        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;
        public override WebSocketState State => _state;
        public override string? SubProtocol => null;

        public override void Abort() => _state = WebSocketState.Aborted;
        public override void Dispose() { }

        public override Task CloseAsync(WebSocketCloseStatus s, string? d, CancellationToken t) => Task.CompletedTask;
        public override Task CloseOutputAsync(WebSocketCloseStatus s, string? d, CancellationToken t) => Task.CompletedTask;

        public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken token)
            => _receive.Task;

        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType type, bool end, CancellationToken token)
        {
            Interlocked.Increment(ref _sent);
            return Task.CompletedTask;
        }
    }

    private static async Task WaitUntil(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!condition() && DateTime.UtcNow < deadline) await Task.Delay(10);
        Assert.True(condition(), $"timed out waiting until {what}");
    }

    private static (WebSocketBroadcaster Broadcaster, Mock<IRadioSource> Radio) Create(TimeSpan? sendTimeout = null)
    {
        var radio = new Mock<IRadioSource>();
        radio.Setup(r => r.GetPreRollBuffer()).Returns(Array.Empty<byte[]>());
        var broadcaster = new WebSocketBroadcaster(radio.Object, NullLogger<WebSocketBroadcaster>.Instance)
        {
            SendTimeout = sendTimeout ?? TimeSpan.FromSeconds(10),
        };
        return (broadcaster, radio);
    }

    /// <summary>Kept out of line so no local in the test method keeps a buffer alive.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<WeakReference> RaiseTrackedAudio(Mock<IRadioSource> radio, int count)
    {
        var refs = new List<WeakReference>(count);
        for (int i = 0; i < count; i++)
        {
            var pcm = new byte[3840];
            refs.Add(new WeakReference(pcm));
            radio.Raise(r => r.OnAudio += null, AudioChunk.Stereo48k(pcm));
        }
        return refs;
    }

    private static long CollectedHeapBytes()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        return GC.GetTotalMemory(forceFullCollection: true);
    }

    [Fact]
    public async Task StalledAudioClient_DoesNotRetainEveryChunk()
    {
        var (broadcaster, radio) = Create();
        _ = broadcaster.HandleAudioConnection(new StalledWebSocket(), LiveAudioCodec.LegacyPcm);

        // 100 seconds of parallel-scan audio.
        var refs = RaiseTrackedAudio(radio, 5000);
        await Task.Delay(100);
        CollectedHeapBytes();

        int alive = refs.Count(r => r.IsAlive);
        GC.KeepAlive(broadcaster);
        Assert.True(alive <= 150, $"{alive} of {refs.Count} audio chunks are still held for a stalled client");
    }

    [Fact]
    public async Task StalledControlClient_DoesNotRetainEveryStateUpdate()
    {
        var (broadcaster, radio) = Create();
        _ = broadcaster.HandleControlConnection(new StalledWebSocket());

        // About 50 KB of JSON each, like the live state with its RF spectrum.
        var spectrum = Enumerable.Range(0, 1000)
            .Select(i => new SpectrumPoint(154.0 + i * 0.001875, -50.123456789012))
            .ToArray();
        long before = CollectedHeapBytes();

        // Alternating status makes every update "critical", which bypasses the 100 ms throttle.
        for (int i = 0; i < 2000; i++)
        {
            var state = new ScannerState(i % 2 == 0 ? "SCANNING" : "RECEIVING", 0, RfSpectrum: spectrum);
            radio.Raise(r => r.OnStateChanged += null, state);
        }
        await Task.Delay(100);
        long grown = CollectedHeapBytes() - before;

        GC.KeepAlive(broadcaster);
        Assert.True(grown < 10_000_000, $"heap grew {grown / 1_000_000} MB behind a stalled client");
    }

    [Theory]
    [InlineData(LiveAudioCodec.LegacyPcm)]
    [InlineData(LiveAudioCodec.Opus)]
    public async Task StalledAudioClient_IsDisconnectedAfterTheSendTimeout(LiveAudioCodec codec)
    {
        var (broadcaster, radio) = Create(TimeSpan.FromMilliseconds(100));
        var socket = new StalledWebSocket();
        var session = broadcaster.HandleAudioConnection(socket, codec);

        radio.Raise(r => r.OnAudio += null, AudioChunk.Mono48k(new byte[3840]));

        // The session must end although neither its send nor its receive ever completes.
        await session.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, broadcaster.AudioClientCount);
        Assert.Equal(WebSocketState.Aborted, socket.State);
    }

    [Fact]
    public async Task StalledControlClient_IsDisconnectedAfterTheSendTimeout()
    {
        var (broadcaster, _) = Create(TimeSpan.FromMilliseconds(100));
        var socket = new StalledWebSocket();

        // The initial state is enough to stall it.
        await broadcaster.HandleControlConnection(socket).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(0, broadcaster.ControlClientCount);
        Assert.Equal(WebSocketState.Aborted, socket.State);
    }

    /// <summary>Logs are never silently skipped: a client too far behind reconnects and reloads.</summary>
    [Fact]
    public async Task ControlClientWithTooManyUnsentLogs_IsDisconnectedWithoutWaitingForTheTimeout()
    {
        var (broadcaster, radio) = Create(TimeSpan.FromMinutes(5));
        var socket = new StalledWebSocket();
        var session = broadcaster.HandleControlConnection(socket);

        for (int i = 0; i < 1100; i++) radio.Raise(r => r.OnNewLog += null, new CallLog { Id = $"log_{i}" });

        await session.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, broadcaster.ControlClientCount);
        Assert.Equal(WebSocketState.Aborted, socket.State);
    }

    [Fact]
    public async Task HealthyClient_KeepsReceivingWhileAnotherIsStalled()
    {
        var (broadcaster, radio) = Create(TimeSpan.FromMinutes(5));
        _ = broadcaster.HandleControlConnection(new StalledWebSocket());
        var healthy = new HealthyWebSocket();
        _ = broadcaster.HandleControlConnection(healthy);

        for (int i = 0; i < 500; i++) radio.Raise(r => r.OnNewLog += null, new CallLog { Id = $"log_{i}" });

        // The initial state plus every log.
        await WaitUntil(() => healthy.SentCount == 501, "the healthy client has every message");
        Assert.Equal(2, broadcaster.ControlClientCount);
    }

    /// <summary>
    /// The same failure over a real server and socket: a client that connects and never reads.
    /// </summary>
    [Fact]
    public async Task RealClientThatNeverReads_IsDisconnectedAndItsRequestEnds()
    {
        var (broadcaster, radio) = Create(TimeSpan.FromMilliseconds(500));
        var requestEnded = new TaskCompletionSource();

        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app = builder.Build();
        app.UseWebSockets();
        app.Map("/ws/control", async (HttpContext context) =>
        {
            using var ws = await context.WebSockets.AcceptWebSocketAsync();
            await broadcaster.HandleControlConnection(ws);
            requestEnded.TrySetResult();
        });
        await app.StartAsync();

        using var client = new ClientWebSocket();
        var url = new Uri(app.Urls.Single().Replace("http://", "ws://") + "/ws/control");
        await client.ConnectAsync(url, CancellationToken.None);
        await WaitUntil(() => broadcaster.ControlClientCount == 1, "the client is registered");

        // Large messages fill the socket buffers quickly; then the server's send stops completing.
        var log = new CallLog { Id = "big", Transcription = new string('x', 256 * 1024) };
        for (int i = 0; i < 200; i++) radio.Raise(r => r.OnNewLog += null, log);

        await requestEnded.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(0, broadcaster.ControlClientCount);
    }
}
