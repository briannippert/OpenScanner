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
}
