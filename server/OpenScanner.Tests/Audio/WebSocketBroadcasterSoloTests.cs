using System.Net.WebSockets;
using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using OpenScanner.Server.Audio;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Services;
using Xunit;

namespace OpenScanner.Tests.Audio;

/// <summary>Each audio client chooses for itself to hear one channel or the full mix.</summary>
public class WebSocketBroadcasterSoloTests
{
    private static readonly SoloChannel Police = SoloChannel.Of("SDR", 155.5);
    private static readonly SoloChannel Fire = SoloChannel.Of("SDR", 154.25);

    private sealed class FakeWebSocket : WebSocket
    {
        private readonly Channel<(byte[] Data, WebSocketMessageType Type, bool End)> _incoming =
            Channel.CreateUnbounded<(byte[], WebSocketMessageType, bool)>();
        private readonly List<(byte[] Data, WebSocketMessageType Type)> _sent = new();
        private volatile WebSocketState _state = WebSocketState.Open;

        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;
        public override WebSocketState State => _state;
        public override string? SubProtocol => null;
        public override void Abort() => _state = WebSocketState.Aborted;
        public override void Dispose() { }
        public override Task CloseAsync(WebSocketCloseStatus s, string? d, CancellationToken t)
        {
            _state = WebSocketState.Closed;
            return Task.CompletedTask;
        }
        public override Task CloseOutputAsync(WebSocketCloseStatus s, string? d, CancellationToken t) => CloseAsync(s, d, t);

        public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken token)
        {
            var (data, type, end) = await _incoming.Reader.ReadAsync(token);
            data.CopyTo(buffer.AsSpan());
            return new WebSocketReceiveResult(data.Length, type, end);
        }

        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType type, bool end, CancellationToken token)
        {
            lock (_sent) _sent.Add((buffer.ToArray(), type));
            return Task.CompletedTask;
        }

        public void Say(string text, bool end = true) =>
            _incoming.Writer.TryWrite((Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, end));
        public void End() => _incoming.Writer.TryWrite(([], WebSocketMessageType.Close, true));

        /// <summary>The first byte of every audio frame received, which the tests use to tell streams apart.</summary>
        public byte[] Heard { get { lock (_sent) return _sent.Where(f => f.Type == WebSocketMessageType.Binary).Select(f => f.Data[0]).ToArray(); } }
        public int Announcements { get { lock (_sent) return _sent.Count(f => f.Type == WebSocketMessageType.Text); } }
        public int AudioFrames => Heard.Length;
    }

    private readonly Mock<IRadioSource> _radio = new();
    private readonly WebSocketBroadcaster _broadcaster;
    private IReadOnlyCollection<SoloChannel> _soloed = [];

    public WebSocketBroadcasterSoloTests()
    {
        _radio.Setup(r => r.GetPreRollBuffer()).Returns([[99, 99]]);
        _broadcaster = new WebSocketBroadcaster(_radio.Object, NullLogger<WebSocketBroadcaster>.Instance);
        _broadcaster.SoloedChannelsChanged += s => _soloed = s;
    }

    private static async Task Until(Func<bool> done, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!done() && DateTime.UtcNow < deadline) await Task.Delay(5);
        Assert.True(done(), "timed out waiting until " + what);
    }

    private async Task<(FakeWebSocket Socket, Task Session)> Connect(LiveAudioCodec codec, SoloChannel? solo = null)
    {
        int before = _broadcaster.AudioClientCount;
        var socket = new FakeWebSocket();
        var session = _broadcaster.HandleAudioConnection(socket, codec, solo);
        await Until(() => _broadcaster.AudioClientCount == before + 1, "the session is registered");
        return (socket, session);
    }

    private static byte[] Pcm(byte marker) => Enumerable.Repeat(marker, 1920).ToArray();

    /// <summary>One mixer tick in which both channels are on air.</summary>
    private void Tick()
    {
        _radio.Raise(r => r.OnAudio += null, AudioChunk.Stereo48k([.. Pcm(1), .. Pcm(1)]));
        _radio.Raise(r => r.OnChannelAudio += null, Police, AudioChunk.Mono48k(Pcm(2)));
        _radio.Raise(r => r.OnChannelAudio += null, Fire, AudioChunk.Mono48k(Pcm(3)));
    }

    [Fact]
    public async Task EachClientHearsItsOwnChoice()
    {
        var (mix, _) = await Connect(LiveAudioCodec.Pcm);
        var (police, _) = await Connect(LiveAudioCodec.Pcm, Police);
        var (fire, _) = await Connect(LiveAudioCodec.Pcm, Fire);
        Tick();
        // The pre-roll (99) may be from any channel, so only the mix gets it.
        await Until(() => mix.AudioFrames == 2 && police.AudioFrames == 1 && fire.AudioFrames == 1, "everyone has audio");
        Assert.Equal([99, 1], mix.Heard);
        Assert.Equal([2], police.Heard);
        Assert.Equal([3], fire.Heard);
        Assert.Equal(new[] { Police, Fire }.ToHashSet(), _soloed.ToHashSet());
    }

    [Fact]
    public async Task AClientCanSwitchAndClearItsSolo()
    {
        var (socket, _) = await Connect(LiveAudioCodec.Pcm, Police);
        Tick();
        await Until(() => socket.AudioFrames == 1, "the first solo plays");
        int announced = socket.Announcements;

        socket.Say("""{"type":"SOLO","channel":"SDR:154.25"}""");
        await Until(() => _soloed.Contains(Fire), "the solo switches");
        Assert.DoesNotContain(Police, _soloed);
        Tick();
        await Until(() => socket.AudioFrames == 2, "the second solo plays");
        // Same format, but a new stream, which the client has to be told about.
        Assert.Equal(announced + 1, socket.Announcements);

        socket.Say("""{"type":"SOLO","channel":null}""");
        await Until(() => _soloed.Count == 0, "the solo is cleared");
        Tick();
        await Until(() => socket.AudioFrames == 3, "the mix plays");
        Assert.Equal([2, 3, 1], socket.Heard);
    }

    [Fact]
    public async Task MalformedMessagesChangeNothing()
    {
        var (socket, _) = await Connect(LiveAudioCodec.Pcm, Police);
        foreach (var bad in new[]
                 {
                     "", "nonsense", "[]", "{}", """{"type":"SOLO"}""", """{"type":1,"channel":null}""",
                     """{"type":"SOLO","channel":"SDR:NaN"}""", """{"type":"SOLO","channel":"SDR:-1"}""",
                     """{"type":"SOLO","channel":"OTHER:154.25"}""", """{"type":"SOLO","channel":154.25}""",
                 }) socket.Say(bad);
        // A message in parts is ignored as a whole, including a last part that looks complete.
        socket.Say("x", end: false);
        socket.Say("""{"type":"SOLO","channel":null}""");
        await Task.Delay(100);
        Tick();
        await Until(() => socket.AudioFrames == 1, "audio arrives");
        Assert.Equal([2], socket.Heard);
    }

    [Fact]
    public async Task OpusListenersShareOneEncoderPerChannel_ReleasedWithTheLast()
    {
        var (a, aSession) = await Connect(LiveAudioCodec.Opus, Police);
        var (b, bSession) = await Connect(LiveAudioCodec.Opus, Police);
        for (int i = 0; i < 5; i++) Tick();
        await Until(() => a.AudioFrames >= 4 && b.AudioFrames >= 4, "both hear it");
        Assert.Equal(1, _broadcaster.SoloEncoderCount); // and none for Fire, which nobody solos

        a.End();
        await aSession.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, _broadcaster.SoloEncoderCount);
        b.End();
        await bSession.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, _broadcaster.SoloEncoderCount);
        Assert.Empty(_soloed);
    }

    [Fact]
    public void ReceiversAreDifferentChannels_AndFrequenciesMatchToTheHertz()
    {
        Assert.NotEqual(SoloChannel.Of("SDR", 155.5), SoloChannel.Of("DM1701", 155.5));
        Assert.Equal(SoloChannel.Of(null, 155.5), SoloChannel.Of("SDR", 155.49999999999997));
        Assert.Equal(SoloChannel.Of("DM1701", 155.5), SoloChannel.Parse("DM1701:155.5"));
        foreach (var bad in new[] { null, "", "155.5", "SDR:", "SDR:0", "SDR:1e300", "sdr:155.5", "SDR:155.5:1" })
            Assert.Null(SoloChannel.Parse(bad));
    }
}
