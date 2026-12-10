using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenScanner.Server.Devices.Dm1701;
using OpenScanner.Server.DSP;

namespace OpenScanner.Tests;

/// <summary>The client's wire protocol, against local HTTP, WebSocket and UDP services that stand in for the radio.</summary>
public sealed class Dm1701ClientTests : IAsyncLifetime
{
    private const string Status =
        """{"radio":"DM-1701","state":"rx","vfo":false,"codeplug":3,"zone":4,"pos":1,"channel":"SFD","rx_hz":155887500,"mode":"fm","rssi_dbm":-72}""";

    private readonly ConcurrentQueue<string> _texts = new();
    private readonly ConcurrentQueue<(byte Command, byte[] Payload)> _requests = new();
    private readonly Queue<byte> _replies = new();
    private readonly CancellationTokenSource _stop = new(TimeSpan.FromSeconds(20));
    private readonly UdpClient _udp = new(new IPEndPoint(IPAddress.Loopback, 0));
    private WebApplication _app = null!;
    private Dm1701Client _client = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _app = builder.Build();
        _app.UseWebSockets();
        _app.Map("/ws", async (HttpContext context) =>
        {
            using var ws = await context.WebSockets.AcceptWebSocketAsync();
            await ws.SendAsync("""{"hello":1,"proto":1,"audio":true}"""u8.ToArray(), WebSocketMessageType.Text, true, _stop.Token);
            await ws.SendAsync(Encoding.ASCII.GetBytes(Status), WebSocketMessageType.Text, true, _stop.Token);
            await ws.SendAsync(new byte[] { (byte)'S', 0, 9, 9 }, WebSocketMessageType.Binary, true, _stop.Token);
            await ws.SendAsync(new byte[] { (byte)'A', 0, 1, 2, 3, 4 }, WebSocketMessageType.Binary, true, _stop.Token);
            var buffer = new byte[256];
            while (_texts.Count < 3)
            {
                var r = await ws.ReceiveAsync(buffer, _stop.Token);
                _texts.Enqueue(Encoding.ASCII.GetString(buffer, 0, r.Count));
            }
            await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, null, _stop.Token);
        });
        _app.MapGet("/api/view", (string section) => Results.Text($$"""{"section":"{{section}}","txlim":"block"}""", "application/json"));
        await _app.StartAsync();
        var url = new Uri(_app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First());

        _ = Task.Run(async () =>
        {
            while (!_stop.IsCancellationRequested)
            {
                var d = await _udp.ReceiveAsync(_stop.Token);
                Assert.True(DebugLinkFrame.TryParse(d.Buffer, out var command, out var sequence, out var payload));
                _requests.Enqueue((command, payload));
                byte status = _replies.TryDequeue(out var s) ? s : (byte)0;
                if (status == 0xEE) continue;   // a lost reply
                var body = command == 0x1C && payload[0] == 2 ? BlockReply(payload) : new[] { status };
                // As the radio does: at most 512 bytes in a datagram.
                foreach (var part in DebugLinkFrame.Build((byte)(command | 0x80), sequence, body).Chunk(512))
                    await _udp.SendAsync(part, d.RemoteEndPoint, _stop.Token);
            }
        });
        _client = new Dm1701Client(IPAddress.Loopback, url.Port, ((IPEndPoint)_udp.Client.LocalEndPoint!).Port);
    }

    private readonly byte[] _block = Enumerable.Range(0, 4096).Select(i => (byte)(i * i / 7)).ToArray();

    /// <summary>A READ answer: at most 1000 bytes of the block's LZ4 stream, from the offset asked for.</summary>
    private byte[] BlockReply(byte[] request)
    {
        var stream = Lz4Block.Encode(_block);
        int offset = BitConverter.ToUInt16(request, 5);
        return new byte[] { 0 }.Concat(request[1..5]).Append((byte)1).Concat(BitConverter.GetBytes((ushort)stream.Length))
            .Concat(BitConverter.GetBytes(DebugLinkFrame.Crc32(_block))).Concat(request[5..7]).Append((byte)0)
            .Concat(stream.Skip(offset).Take(1000)).ToArray();
    }

    [Fact]
    public async Task Block_IsPutTogetherFromSeveralRepliesAndDatagrams() =>
        Assert.Equal(_block, await _client.ReadBlockAsync(0x3000, default));

    public async Task DisposeAsync()
    {
        await _stop.CancelAsync();
        await _client.DisposeAsync();
        await _app.DisposeAsync();
        _udp.Dispose();
    }

    [Fact]
    public async Task WebSocket_DeliversStatusAndAudio_AndSendsOnlySelectAndAudio()
    {
        await _client.ConnectAsync(_stop.Token);
        var statuses = new List<Dm1701Status>();
        var audio = new List<byte[]>();
        var receive = _client.ReceiveAsync(statuses.Add, audio.Add, _stop.Token);
        await _client.SetAudioAsync(true, _stop.Token);
        await _client.SelectAsync(4, 1, _stop.Token);
        await _client.SetAudioAsync(false, _stop.Token);
        await receive;

        Assert.Equal(new Dm1701Status(true, 4, 1, "SFD", 155887500, -72, 3), Assert.Single(statuses));
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, Assert.Single(audio));
        Assert.Equal(new[] { "a1", "select?zone=4&pos=1", "a0" }, _texts);
    }

    [Fact]
    public async Task DebugLink_SendsScanAndBlock_AndRetriesBusyAndLost()
    {
        _replies.Enqueue(DebugLinkFrame.StatusBusy);
        _replies.Enqueue(0xEE);
        await _client.BlockTransmitAsync(true, _stop.Token);
        await _client.ScanAsync(Dm1701Scan.Zone, _stop.Token);

        Assert.All(_requests, r => Assert.Equal(0x0A, r.Command));
        Assert.Equal(new[] { "230100", "230100", "230100", "1401" }, _requests.Select(r => Convert.ToHexString(r.Payload)));
    }

    [Fact]
    public async Task DebugLink_RefusalThrows()
    {
        _replies.Enqueue(7);
        await Assert.ThrowsAsync<Dm1701RefusedException>(() => _client.ScanAsync(Dm1701Scan.Skip, _stop.Token));
    }

    [Fact]
    public async Task View_IsReadAsJson() =>
        Assert.Equal("block", (await _client.GetViewAsync("core", _stop.Token)).GetProperty("txlim").GetString());

    [Fact]
    public void Crc_MatchesThePublishedCheckValue() => Assert.Equal(0x29B1, DebugLinkFrame.Crc("123456789"u8));

    [Fact]
    public void Crc32_MatchesThePublishedCheckValue() => Assert.Equal(0xCBF43926u, DebugLinkFrame.Crc32("123456789"u8));

    [Theory]
    [InlineData("", 0x706C)]
    [InlineData("A", 0x18A9)]
    [InlineData("T3 Ops", 0x1687)]
    [InlineData("Sixteen chars!!!", 0xCDD2)]
    public void NameCheck_MatchesTheRadiosSpec(string name, int check) =>
        Assert.Equal(check, Dm1701Codeplug.NameCheck(Encoding.ASCII.GetBytes(name.PadRight(16, '\0'))));

    [Theory]
    [InlineData("97.4", 0x0974)]
    [InlineData("100", 0x1000)]
    [InlineData("D023", 0x8023)]
    [InlineData("D023I", 0xC023)]
    [InlineData("", 0xFFFF)]
    public void Tone_IsStoredAsTheRadioDoes(string text, int word) => Assert.Equal(word, Dm1701Codeplug.ParseTone(text));

    [Fact]
    public void Lz4_DecodesMatches_AndItsOwnOutput()
    {
        // "abc", then 9 bytes from 3 back, then "xyzzy".
        Assert.Equal("abcabcabcabcxyzzy"u8.ToArray(), Lz4Block.Decode(new byte[] { 0x35, 97, 98, 99, 3, 0, 0x50, 120, 121, 122, 122, 121 }, 17));
        var block = new byte[4096];
        new Random(1).NextBytes(block);
        var stream = Lz4Block.Encode(block);
        Assert.InRange(stream.Length, 4097, 4128);      // the longest the radio takes
        Assert.Equal(block, Lz4Block.Decode(stream, 4096));
        Assert.Throws<InvalidDataException>(() => Lz4Block.Decode(stream.AsSpan(0, 4000), 4096));
    }

    [Theory]
    [InlineData(0xE000)]    // the radio's keys
    [InlineData(0x7000)]
    [InlineData(0x3001)]
    [InlineData(0x10000)]
    public async Task Blocks_OtherThanChannelsAndZones_AreNeverTouched(int address)
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _client.ReadBlockAsync(address, default));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _client.WriteBlocksAsync(new Dictionary<int, byte[]> { [address] = new byte[4096] }, default));
        Assert.Empty(_requests);
    }

    [Fact]
    public void Frame_WithABadCrcIsRejected()
    {
        var frame = DebugLinkFrame.Build(0x0A, 1, new byte[] { 20, 1 });
        frame[^1] ^= 1;
        Assert.False(DebugLinkFrame.TryParse(frame, out _, out _, out _));
    }

    [Theory]
    [InlineData("13.1.2.3", "12.1.2.3")]
    [InlineData("192.168.1.5", null)]
    public void RadioAddress_ComesFromTheAddressItGaveUs(string host, string? radio) =>
        Assert.Equal(radio, Dm1701ClientFactory.RadioAddressFor(IPAddress.Parse(host))?.ToString());

    [Theory]
    [InlineData("0244010203AB", true)]
    [InlineData("0245010203AB", false)]
    [InlineData("", false)]
    public void RadioAdapter_IsKnownByItsMac(string mac, bool radio) =>
        Assert.Equal(radio, Dm1701ClientFactory.IsRadioMac(System.Net.NetworkInformation.PhysicalAddress.Parse(mac)));

    [Theory]
    [InlineData("13.1.2.3", true)]
    [InlineData("192.168.68.130", false)]
    [InlineData(null, false)]
    public void InternetTrafficToTheRadio_IsNoticed(string? local, bool bad) =>
        Assert.Equal(bad, Dm1701ClientFactory.RoutesInternetToRadio(local == null ? null : IPAddress.Parse(local)));

    [Theory]
    [InlineData("none:0", "")]
    [InlineData("ctcss:1000", "100.0")]
    [InlineData("dcs:19", "D023")]
    public void Tone_IsReadable(string radio, string label) => Assert.Equal(label, Dm1701ChannelSync.ToneLabel(radio));

    [Theory]
    [InlineData(1000)]
    [InlineData(3000)]
    public void Upsampler_KeepsAToneAndItsLevel_AcrossBlocks(double hz)
    {
        var up = new Upsampler8To48();
        var output = new List<short>();
        for (int block = 0; block < 20; block++)
        {
            var pcm = new byte[320];
            for (int i = 0; i < 160; i++)
                BitConverter.TryWriteBytes(pcm.AsSpan(i * 2), (short)(10000 * Math.Sin(2 * Math.PI * hz * (block * 160 + i) / 8000)));
            var chunk = up.Process(pcm);
            Assert.Equal(1920, chunk.Length);
            for (int i = 0; i < chunk.Length; i += 2) output.Add(BitConverter.ToInt16(chunk, i));
        }

        var steady = output.Skip(960).ToArray();
        double Level(double f)
        {
            double re = 0, im = 0;
            for (int i = 0; i < steady.Length; i++)
            {
                re += steady[i] * Math.Cos(2 * Math.PI * f * i / 48000);
                im += steady[i] * Math.Sin(2 * Math.PI * f * i / 48000);
            }
            return 2 * Math.Sqrt(re * re + im * im) / steady.Length;
        }
        Assert.InRange(Level(hz), 9500, 10500);
        Assert.InRange(Level(8000 - hz), 0, 100);       // the image an unfiltered conversion would leave
    }
}
