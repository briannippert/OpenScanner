using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace OpenScanner.Server.Devices.Dm1701;

/// <summary>
/// Talks to the radio over three of its network services: the WebSocket at <c>/ws</c> (status, audio, channel select),
/// the JSON views at <c>/api/view</c>, and the debug link on UDP (scan, transmit block, editing channels).
/// </summary>
public sealed class Dm1701Client : IDm1701Client
{
    private const byte CommandRadio = 0x0A;
    private const byte CommandCodeplug = 0x1C;
    private const byte CommandKey = 0x23;
    private const byte KeyGet = 1, KeySet = 2, KeyRemove = 3;
    private const ushort FirstChannelTag = 0x0400;
    private const byte FormatLz4 = 1, FormatBlank = 2;
    private const byte StateCommitting = 3, StateDone = 4;
    private const int DataLength = 61;
    private const byte OpScan = 20;
    private const byte OpTransmitLimit = 35;
    private const int AudioHeaderLength = 2;
    private const int RequestAttempts = 5;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan BusyDelay = TimeSpan.FromMilliseconds(30);
    private static readonly TimeSpan FlashTimeout = TimeSpan.FromSeconds(3);      // erasing and writing take a while
    private static readonly TimeSpan CommitTimeout = TimeSpan.FromSeconds(20);

    private readonly IPAddress _address;
    private readonly int _httpPort;
    private readonly HttpClient _http;
    private readonly UdpClient _udp;
    private readonly ClientWebSocket _ws = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly SemaphoreSlim _requestLock = new(1, 1);
    private byte _sequence;

    /// <summary>Initializes a new instance of the <see cref="Dm1701Client"/> class.</summary>
    /// <inheritdoc />
    public string? RadioIdentity => System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => Dm1701ClientFactory.IsRadioMac(n.GetPhysicalAddress()))
        .Where(n => n.GetIPProperties().UnicastAddresses.Any(a => Dm1701ClientFactory.RadioAddressFor(a.Address)?.Equals(_address) == true))
        .Select(n => n.GetPhysicalAddress().ToString()).FirstOrDefault();

    public Dm1701Client(IPAddress address, int httpPort = 80, int debugPort = 3334)
    {
        _address = address;
        _httpPort = httpPort;
        // No proxy: the radio is on a point-to-point USB link.
        _http = new HttpClient(new SocketsHttpHandler { UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(3) })
        {
            BaseAddress = new Uri($"http://{address}:{httpPort}"),
            Timeout = TimeSpan.FromSeconds(5),
        };
        _udp = new UdpClient(AddressFamily.InterNetwork);
        _udp.Connect(address, debugPort);
        _ws.Options.Proxy = null;
        // The radio pings every 5 s and receiving answers it. A lost radio is noticed by the caller's view polls.
        _ws.Options.KeepAliveInterval = TimeSpan.Zero;
    }

    /// <inheritdoc />
    public async Task ConnectAsync(CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        await _ws.ConnectAsync(new Uri($"ws://{_address}:{_httpPort}/ws"), timeout.Token);
    }

    /// <inheritdoc />
    public async Task ReceiveAsync(Action<Dm1701Status> onStatus, Action<byte[]> onAudio, CancellationToken token)
    {
        var buffer = new byte[4096];
        using var message = new MemoryStream();
        while (true)
        {
            message.SetLength(0);
            ValueWebSocketReceiveResult result;
            do
            {
                result = await _ws.ReceiveAsync(buffer.AsMemory(), token);
                if (result.MessageType == WebSocketMessageType.Close) return;
                message.Write(buffer, 0, result.Count);
            } while (!result.EndOfMessage);

            var data = message.GetBuffer().AsSpan(0, (int)message.Length);
            if (result.MessageType == WebSocketMessageType.Binary)
            {
                if (data.Length > AudioHeaderLength && data[0] == (byte)'A') onAudio(data[AudioHeaderLength..].ToArray());
            }
            else if (ParseStatus(data) is { } status)
            {
                onStatus(status);
            }
        }
    }

    /// <summary>Reads a status message; null for the hello and error messages.</summary>
    internal static Dm1701Status? ParseStatus(ReadOnlySpan<byte> json)
    {
        var reader = new Utf8JsonReader(json);
        using var doc = JsonDocument.ParseValue(ref reader);
        var root = doc.RootElement;
        if (!root.TryGetProperty("state", out var state) || !root.TryGetProperty("rx_hz", out var hz)) return null;
        return new Dm1701Status(
            Receiving: state.GetString() == "rx",
            Zone: root.GetProperty("zone").GetInt32(),
            Position: root.GetProperty("pos").GetInt32(),
            ChannelName: root.GetProperty("channel").GetString() ?? "",
            RxHz: hz.GetInt64(),
            RssiDbm: root.TryGetProperty("rssi_dbm", out var rssi) ? rssi.GetDouble() : -130,
            CodeplugEdits: root.TryGetProperty("codeplug", out var edits) ? edits.GetInt64() : 0);
    }

    /// <inheritdoc />
    public Task SetAudioAsync(bool on, CancellationToken token) => SendTextAsync(on ? "a1" : "a0", token);

    /// <inheritdoc />
    public Task SelectAsync(int zone, int position, CancellationToken token) =>
        SendTextAsync($"select?zone={zone}&pos={position}", token);

    private async Task SendTextAsync(string text, CancellationToken token)
    {
        await _sendLock.WaitAsync(token);
        try
        {
            await _ws.SendAsync(Encoding.ASCII.GetBytes(text), WebSocketMessageType.Text, endOfMessage: true, token);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    /// <inheritdoc />
    public Task ScanAsync(Dm1701Scan command, CancellationToken token) =>
        RequestAsync(new[] { OpScan, (byte)command }, token);

    /// <inheritdoc />
    public Task BlockTransmitAsync(bool block, CancellationToken token) =>
        RequestAsync(new byte[] { OpTransmitLimit, (byte)(block ? 1 : 0), 0 }, token);

    private Task RequestAsync(byte[] payload, CancellationToken token) => RequestAsync(CommandRadio, payload, RequestTimeout, token);

    /// <summary>Sends a request until it is answered, and returns the answer without its status byte.</summary>
    private async Task<byte[]> RequestAsync(byte command, byte[] payload, TimeSpan timeout, CancellationToken token)
    {
        await _requestLock.WaitAsync(token);
        try
        {
            for (int attempt = 0; attempt < RequestAttempts; attempt++)
            {
                var sequence = ++_sequence;
                await _udp.SendAsync(DebugLinkFrame.Build(command, sequence, payload), token);
                var reply = await ReadReplyAsync(command, sequence, timeout, token);
                if (reply is null) continue;    // lost: repeating is safe, or refused and then fails
                if (reply[0] == DebugLinkFrame.StatusOk) return reply[1..];
                if (reply[0] != DebugLinkFrame.StatusBusy) throw new Dm1701RefusedException(command, payload[0], reply[0]);
                await Task.Delay(BusyDelay, token);
            }
            throw new IOException($"The radio didn't answer request {command}/{payload[0]}.");
        }
        finally
        {
            _requestLock.Release();
        }
    }

    private async Task<byte[]?> ReadReplyAsync(byte command, byte sequence, TimeSpan wait, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(wait);
        var received = new List<byte>();        // the radio sends a long reply in datagrams of 512 bytes
        try
        {
            while (true)
            {
                received.AddRange((await _udp.ReceiveAsync(timeout.Token)).Buffer);
                while (DebugLinkFrame.TakeFrame(received) is { } frame)
                    if (DebugLinkFrame.TryParse(frame, out var answered, out var seq, out var reply)
                        && answered == (command | 0x80) && seq == sequence && reply.Length > 0)
                        return reply;
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return null;
        }
    }

    // ---------------------------------------------------------------- channels and zones (RadioFoundry's cps-fast.md)

    private Task<byte[]> CodeplugAsync(CancellationToken token, params byte[] payload) =>
        RequestAsync(CommandCodeplug, payload, FlashTimeout, token);

    /// <inheritdoc />
    public async Task<byte[]> ReadBlockAsync(int address, CancellationToken token)
    {
        CheckEditable(address);
        var stream = new List<byte>();
        while (true)
        {
            var request = new byte[7];
            request[0] = 2;
            BinaryPrimitives.WriteInt32LittleEndian(request.AsSpan(1), address);
            BinaryPrimitives.WriteUInt16LittleEndian(request.AsSpan(5), (ushort)stream.Count);
            var reply = await CodeplugAsync(token, request);
            if (reply.Length < 14) throw new IOException("The radio sent a short channel block.");
            int length = BinaryPrimitives.ReadUInt16LittleEndian(reply.AsSpan(5));
            stream.AddRange(reply[14..]);
            if (stream.Count < length && reply.Length > 14) continue;

            byte[] block;
            try
            {
                block = reply[4] == FormatBlank ? Blank() : Lz4Block.Decode(stream.ToArray(), Dm1701Codeplug.BlockSize);
            }
            catch (InvalidDataException ex)
            {
                throw new IOException("The radio sent a damaged channel block.", ex);
            }
            if (DebugLinkFrame.Crc32(block) != BinaryPrimitives.ReadUInt32LittleEndian(reply.AsSpan(7)))
                throw new IOException("The radio sent a damaged channel block.");
            return block;
        }
    }

    /// <inheritdoc />
    public async Task WriteBlocksAsync(IReadOnlyDictionary<int, byte[]> blocks, CancellationToken token)
    {
        foreach (var address in blocks.Keys) CheckEditable(address);
        await CodeplugAsync(token, 3, 1);       // staged: nothing changes before the commit
        try
        {
            foreach (var (address, block) in blocks) await StageBlockAsync(address, block, token);
        }
        catch
        {
            try { await CodeplugAsync(CancellationToken.None, 9); }
            catch (IOException) { /* it forgets the session by itself after 10 s */ }
            throw;
        }
        await CommitAsync();

        foreach (var (address, block) in blocks)
            if (!(await ReadBlockAsync(address, token)).AsSpan().SequenceEqual(block))
                throw new IOException("The radio's channels are not what was written.");
    }

    private async Task StageBlockAsync(int address, byte[] block, CancellationToken token)
    {
        bool blank = block.AsSpan().SequenceEqual(Blank());
        var stream = blank ? Array.Empty<byte>() : Lz4Block.Encode(block);
        var header = new byte[12];
        header[0] = 4;
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(1), address);
        header[5] = blank ? FormatBlank : FormatLz4;
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), (ushort)stream.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), DebugLinkFrame.Crc32(block));
        await CodeplugAsync(token, header);

        for (int offset = 0; offset < stream.Length; offset += DataLength)
        {
            var piece = stream.AsSpan(offset, Math.Min(DataLength, stream.Length - offset));
            var data = new byte[3 + piece.Length];
            data[0] = 5;
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(1), (ushort)offset);
            piece.CopyTo(data.AsSpan(3));
            await CodeplugAsync(token, data);
        }
        await CodeplugAsync(token, 6);
    }

    /// <summary>Makes the staged blocks the radio's own. Not cancellable: the radio always finishes a commit.</summary>
    private async Task CommitAsync()
    {
        IOException? failure = null;
        try { await CodeplugAsync(CancellationToken.None, 7); }
        catch (IOException ex) { failure = ex; }        // perhaps only the answer was lost: the state tells

        var until = DateTime.UtcNow + CommitTimeout;
        while (DateTime.UtcNow < until)
        {
            var state = (await CodeplugAsync(CancellationToken.None, 8))[0];
            if (state == StateDone) return;
            if (state != StateCommitting) throw new IOException("The radio didn't save the channels.", failure);
            await Task.Delay(BusyDelay);
        }
        throw new IOException("The radio is still saving the channels. Switch it off and on.");
    }

    private static byte[] Blank()
    {
        var block = new byte[Dm1701Codeplug.BlockSize];
        Array.Fill(block, (byte)0xFF);
        return block;
    }

    private static void CheckEditable(int address)
    {
        if (!Dm1701Codeplug.IsEditable(address)) throw new ArgumentOutOfRangeException(nameof(address), $"{address:X} holds no channels or zones.");
    }

    private static byte[] TagRequest(byte operation, int number, int extra)
    {
        if (number is < 1 or > 1024) throw new ArgumentOutOfRangeException(nameof(number));
        var request = new byte[3 + extra];
        request[0] = operation;
        BinaryPrimitives.WriteUInt16LittleEndian(request.AsSpan(1), (ushort)(FirstChannelTag + number - 1));
        return request;
    }

    /// <inheritdoc />
    public async Task<byte[]?> GetChannelTagAsync(int number, CancellationToken token)
    {
        try
        {
            return (await RequestAsync(CommandKey, TagRequest(KeyGet, number, 0), RequestTimeout, token))[2..];
        }
        catch (Dm1701RefusedException ex) when (ex.Status == DebugLinkFrame.StatusUnavailable)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public async Task SetChannelTagAsync(int number, byte[]? tag, CancellationToken token)
    {
        var request = TagRequest(tag == null ? KeyRemove : KeySet, number, tag == null ? 0 : 2 + tag.Length);
        tag?.CopyTo(request, 5);
        await RequestAsync(CommandKey, request, FlashTimeout, token);
        var stored = await GetChannelTagAsync(number, token);
        if (tag == null ? stored != null : stored == null || !tag.AsSpan().SequenceEqual(stored))
            throw new IOException("The radio didn't save the channel's mode.");
    }

    /// <inheritdoc />
    public async Task<JsonElement> GetViewAsync(string section, CancellationToken token)
    {
        var json = await _http.GetByteArrayAsync($"/api/view?section={section}", token);
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        // Dropping the connection is enough: the radio releases the socket's slot and turns its audio off.
        _ws.Dispose();
        _udp.Dispose();
        _http.Dispose();
        return ValueTask.CompletedTask;
    }
}

/// <summary>The radio answered a request with an error.</summary>
public sealed class Dm1701RefusedException : IOException
{
    /// <summary>Initializes a new instance of the <see cref="Dm1701RefusedException"/> class.</summary>
    public Dm1701RefusedException(byte command, byte operation, byte status)
        : base($"The radio refused request {command}/{operation} (status {status}).") => Status = status;

    /// <summary>The debug link's status byte.</summary>
    public byte Status { get; }
}
