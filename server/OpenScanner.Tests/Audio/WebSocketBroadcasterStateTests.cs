using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;
using OpenScanner.Server.Services;
using Xunit;

namespace OpenScanner.Tests.Audio;

public class WebSocketBroadcasterStateTests
{
    /// <summary>
    /// The spectrum is most of a state update and only the RF debug view draws it, so it is sent
    /// only while a radio is in DEBUG: on connecting, and in the updates that follow.
    /// </summary>
    [Fact]
    public async Task SpectrumIsSentOnlyWhileDebugging()
    {
        ScannerState State(string status) => new(status, 1, RfSpectrum: [new SpectrumPoint(155, -60)]);
        var radio = new Mock<IRadioSource>();
        radio.Setup(r => r.GetState()).Returns(State("SCANNING"));
        var broadcaster = new WebSocketBroadcaster(radio.Object, NullLogger<WebSocketBroadcaster>.Instance);

        var sent = System.Threading.Channels.Channel.CreateUnbounded<JsonElement>();
        var closing = new TaskCompletionSource<WebSocketReceiveResult>();
        var socket = new Mock<WebSocket>();
        socket.Setup(s => s.State).Returns(() => closing.Task.IsCompleted ? WebSocketState.Closed : WebSocketState.Open);
        socket.Setup(s => s.ReceiveAsync(It.IsAny<ArraySegment<byte>>(), It.IsAny<CancellationToken>())).Returns(closing.Task);
        socket.Setup(s => s.SendAsync(It.IsAny<ArraySegment<byte>>(), It.IsAny<WebSocketMessageType>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .Returns((ArraySegment<byte> data, WebSocketMessageType _, bool _, CancellationToken _) =>
            {
                sent.Writer.TryWrite(JsonDocument.Parse(Encoding.UTF8.GetString(data)).RootElement.GetProperty("payload"));
                return Task.CompletedTask;
            });
        var connection = broadcaster.HandleControlConnection(socket.Object);

        async Task<(string?, bool)> Next()
        {
            var payload = await sent.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            bool spectrum = payload.TryGetProperty("rfSpectrum", out var s) && s.ValueKind == JsonValueKind.Array;
            return (payload.GetProperty("status").GetString(), spectrum);
        }

        Assert.Equal(("SCANNING", false), await Next());
        radio.Raise(r => r.OnStateChanged += null, State("DEBUG"));
        Assert.Equal(("DEBUG", true), await Next());
        radio.Raise(r => r.OnStateChanged += null, State("RECEIVING"));
        Assert.Equal(("RECEIVING", false), await Next());

        closing.SetResult(new WebSocketReceiveResult(0, WebSocketMessageType.Close, true));
        await connection.WaitAsync(TimeSpan.FromSeconds(10));
    }

    /// <summary>
    /// Connects a client asking for <paramref name="updates"/>, publishes a state and then a call, and
    /// returns everything the client was sent.
    /// </summary>
    private static async Task<List<string>> Receive(StateUpdates updates, ScannerState state)
    {
        var radio = new Mock<IRadioSource>();
        radio.Setup(r => r.GetState()).Returns(state);
        var broadcaster = new WebSocketBroadcaster(radio.Object, NullLogger<WebSocketBroadcaster>.Instance);
        var sent = System.Threading.Channels.Channel.CreateUnbounded<string>();
        var closing = new TaskCompletionSource<WebSocketReceiveResult>();
        var socket = new Mock<WebSocket>();
        socket.Setup(s => s.State).Returns(() => closing.Task.IsCompleted ? WebSocketState.Closed : WebSocketState.Open);
        socket.Setup(s => s.ReceiveAsync(It.IsAny<ArraySegment<byte>>(), It.IsAny<CancellationToken>())).Returns(closing.Task);
        socket.Setup(s => s.SendAsync(It.IsAny<ArraySegment<byte>>(), It.IsAny<WebSocketMessageType>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .Returns((ArraySegment<byte> data, WebSocketMessageType _, bool _, CancellationToken _) =>
            {
                sent.Writer.TryWrite(Encoding.UTF8.GetString(data));
                return Task.CompletedTask;
            });
        var connection = broadcaster.HandleControlConnection(socket.Object, updates);
        radio.Raise(r => r.OnStateChanged += null, state);
        broadcaster.BroadcastLog(new CallLog { Id = "last" });

        var messages = new List<string>();
        do messages.Add(await sent.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
        while (!messages[^1].Contains("NEW_LOG"));
        closing.SetResult(new WebSocketReceiveResult(0, WebSocketMessageType.Close, true));
        await connection.WaitAsync(TimeSpan.FromSeconds(10));
        return messages;
    }

    private static ParallelChannelState Scanned(Channel channel) => new(channel, false, -55.25, false, DeviceId: "sn:00000001");

    private static Channel Saved(int id) =>
        new(150 + id / 40.0, $"County Dispatch {id}", "Sheriff dispatch", tag: "Law Dispatch", license: "KAB123") { Id = id };

    [Fact]
    public async Task CompactUpdatesNameSavedChannelsById()
    {
        var followed = new Channel(155.5, "Followed call", "") { Id = 1, TrunkSystem = Saved(1) };
        var state = new ScannerState("SCANNING", 1, ParallelChannels: [Scanned(Saved(1)), Scanned(followed), Scanned(new Channel(156, "Unsaved", ""))]);

        var messages = await Receive(StateUpdates.Compact, state);

        var channels = JsonDocument.Parse(messages[0]).RootElement.GetProperty("payload").GetProperty("parallelChannels");
        Assert.Equal(1, channels[0].GetProperty("channelId").GetInt32());
        Assert.False(channels[0].TryGetProperty("channel", out _));
        Assert.Equal(-55.25, channels[0].GetProperty("signalStrength").GetDouble());
        Assert.False(channels[0].GetProperty("isActive").GetBoolean());
        Assert.False(channels[0].TryGetProperty("encryptedCall", out _));
        foreach (var (index, name) in new[] { (1, "Followed call"), (2, "Unsaved") })
        {
            Assert.False(channels[index].TryGetProperty("channelId", out _));
            Assert.Equal(name, channels[index].GetProperty("channel").GetProperty("alphaTag").GetString());
        }
    }

    /// <summary>The page tells a missing reading (an older server) from a null one (nothing measured).</summary>
    [Fact]
    public async Task CompactUpdatesKeepANullSignalReading()
    {
        var state = new ScannerState("SCANNING", 1, ParallelChannels: [Scanned(Saved(1)) with { CurrentSignalDb = null }]);
        var channel = JsonDocument.Parse((await Receive(StateUpdates.Compact, state))[0]).RootElement.GetProperty("payload").GetProperty("parallelChannels")[0];
        Assert.Equal(JsonValueKind.Null, channel.GetProperty("currentSignalDb").ValueKind);
    }

    [Fact]
    public async Task ClientsThatDoNotAskGetEveryChannelInFull()
    {
        var messages = await Receive(StateUpdates.Full, new ScannerState("SCANNING", 1, ParallelChannels: [Scanned(Saved(1))]));
        var channel = JsonDocument.Parse(messages[0]).RootElement.GetProperty("payload").GetProperty("parallelChannels")[0];
        Assert.Equal("County Dispatch 1", channel.GetProperty("channel").GetProperty("alphaTag").GetString());
        Assert.False(channel.TryGetProperty("channelId", out _));
        Assert.Equal(JsonValueKind.Null, channel.GetProperty("encryptedCall").ValueKind);
    }

    [Fact]
    public async Task ClientsCanLeaveStateOut() =>
        Assert.Contains("NEW_LOG", Assert.Single(await Receive(StateUpdates.None, new ScannerState("SCANNING", 1))));

    /// <summary>A budget: these go out up to ten times a second to every open page.</summary>
    [Fact]
    public async Task CompactUpdatesStaySmall()
    {
        var state = new ScannerState("SCANNING", 1, ParallelChannels: Enumerable.Range(1, 40).Select(id => Scanned(Saved(id))).ToArray());
        var full = (await Receive(StateUpdates.Full, state))[0].Length;
        var compact = (await Receive(StateUpdates.Compact, state))[0].Length;
        Assert.True(compact < 8_000 && compact < full / 4, $"compact {compact} bytes, full {full} bytes");
    }

    [Theory]
    [InlineData("compact", StateUpdates.Compact)]
    [InlineData("none", StateUpdates.None)]
    [InlineData(null, StateUpdates.Full)]
    [InlineData("other", StateUpdates.Full)]
    public void UnknownRequestsGetFullUpdates(string? query, StateUpdates expected) => Assert.Equal(expected, CompactState.Parse(query));
}
