using System.Collections.Concurrent;
using System.Text.Json;
using OpenScanner.Server.Devices.Dm1701;

namespace OpenScanner.Tests;

/// <summary>A DM-1701 in memory: two zones, its scan and transmit block, and whatever a test puts on the air.</summary>
public sealed class FakeDm1701 : IDm1701ClientFactory
{
    public record RadioChannel(string Name, long Hz, string Mode, string Tone = "ctcss:1567", bool Wide = false);

    /// <summary>The radio's stored channels, once a test edits them. The zones above follow it.</summary>
    public FakeCodeplug? Codeplug;

    private int Number(int zone, int position) => Codeplug?.Members(zone)[position] ?? Zones.Take(zone).Sum(z => z.Channels.Length) + position + 1;

    private FakeCodeplug Stored => Codeplug ??= new FakeCodeplug(Zones);

    public List<(string Name, RadioChannel[] Channels)> Zones { get; } = new()
    {
        ("HOME", new[] { new RadioChannel("POLICE", 155_032_500, "p25"), new RadioChannel("FIRE", 154_280_000, "fm") }),
        ("WORK", new[] { new RadioChannel("DMR 1", 158_400_000, "dmr"), new RadioChannel("DMR FM", 158_400_000, "fm"), new RadioChannel("FIRE", 154_280_000, "fm") }),
    };

    public ConcurrentQueue<string> Commands { get; } = new();
    public ConcurrentDictionary<string, object> CallView { get; } = new();
    public int Zone, Position, Connections;
    public string Scan = "off";
    public bool TransmitBlocked, IgnoreTransmitBlock, Attached = true;
    public long CodeplugEdits;
    private Client? _client;

    /// <summary>When set, the scan moves by itself, as the radio's does.</summary>
    public bool Moving;

    public ConcurrentDictionary<int, bool> Skipped { get; } = new();
    public ConcurrentDictionary<int, bool> Visited { get; } = new();
    private static readonly TimeSpan Dwell = TimeSpan.FromMilliseconds(150);
    private readonly System.Diagnostics.Stopwatch _onChannel = System.Diagnostics.Stopwatch.StartNew();
    private readonly object _move = new();

    private void Advance(bool now = false)
    {
        lock (_move)
        {
            if (!Moving || Scan != "zone" || (!now && _onChannel.Elapsed < Dwell)) return;
            int count = Zones[Zone].Channels.Length;
            for (int i = 0; i < count; i++)
            {
                Position = (Position + 1) % count;
                if (!Skipped.ContainsKey(Position)) break;
            }
            Visited[Position] = true;
            _onChannel.Restart();
        }
    }

    public IDm1701Client? Create() => Attached ? _client = new Client(this) : null;

    /// <summary>Puts a signal on a channel, as the scan stopping there would.</summary>
    public void Receive(int position, bool receiving = true)
    {
        Position = position;
        SendStatus(receiving);
    }

    public void SendStatus(bool receiving = false)
    {
        var c = Zones[Zone].Channels[Position];
        _client?.OnStatus?.Invoke(new Dm1701Status(receiving, Zone, Position, c.Name, c.Hz, -80, CodeplugEdits));
    }

    public void SendAudio(int frames)
    {
        for (int i = 0; i < frames; i++) _client?.OnAudio?.Invoke(new byte[320]);
    }

    public void Drop() => _client?.Ended.TrySetException(new IOException("unplugged"));

    private sealed class Client : IDm1701Client
    {
        private readonly FakeDm1701 _radio;
        public readonly TaskCompletionSource Ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Action<Dm1701Status>? OnStatus;
        public Action<byte[]>? OnAudio;

        public string? RadioIdentity => "FAKE1701";
        public Client(FakeDm1701 radio) => _radio = radio;

        public Task ConnectAsync(CancellationToken token)
        {
            _radio.Connections++;
            return Task.CompletedTask;
        }

        public Task ReceiveAsync(Action<Dm1701Status> onStatus, Action<byte[]> onAudio, CancellationToken token)
        {
            (OnStatus, OnAudio) = (onStatus, onAudio);
            return Ended.Task.WaitAsync(token);
        }

        public Task SetAudioAsync(bool on, CancellationToken token) => Log($"audio {on}");

        public Task SelectAsync(int zone, int position, CancellationToken token)
        {
            (_radio.Zone, _radio.Position, _radio.Scan) = (zone, position, "off");
            _radio.Skipped.Clear();
            return Log($"select {zone} {position}");
        }

        public Task ScanAsync(Dm1701Scan command, CancellationToken token)
        {
            if (command == Dm1701Scan.Skip)
            {
                _radio.Advance();
                _radio.Skipped[_radio.Position] = true;
                _radio.Advance(now: true);
            }
            else
            {
                _radio.Scan = command == Dm1701Scan.Zone ? "zone" : "off";
                _radio.Skipped.Clear();
            }
            return Log($"scan {command}");
        }

        public Task BlockTransmitAsync(bool block, CancellationToken token)
        {
            _radio.TransmitBlocked = block && !_radio.IgnoreTransmitBlock;
            return Log($"block {block}");
        }

        public Task<JsonElement> GetViewAsync(string section, CancellationToken token)
        {
            _radio.Advance();
            var (name, channels) = _radio.Zones[_radio.Zone];
            var c = channels[_radio.Position];
            object view = section switch
            {
                "core" => new Dictionary<string, object>
                {
                    ["vfo"] = 0, ["mode"] = c.Mode, ["zone_index"] = _radio.Zone, ["zone_pos"] = _radio.Position,
                    ["zone_size"] = channels.Length, ["zone_count"] = _radio.Zones.Count, ["zone_name"] = name,
                    ["channel_name"] = c.Name, ["channel_number"] = _radio.Number(_radio.Zone, _radio.Position), ["rx_hz"] = c.Hz, ["txlim"] = _radio.TransmitBlocked ? "block" : "off",
                },
                "channel" => new Dictionary<string, object>
                {
                    ["ch.bw"] = c.Wide ? "25k" : "12k5", ["ch.rx_tone"] = c.Tone, ["ch.timeslot"] = 1, ["ch.color_code"] = 9,
                },
                "features" => new Dictionary<string, object> { ["scan"] = _radio.Scan },
                _ => _radio.CallView,
            };
            return Task.FromResult(JsonSerializer.SerializeToElement(view));
        }

        public Task<byte[]> ReadBlockAsync(int address, CancellationToken token) =>
            Task.FromResult(_radio.Stored.Image.AsSpan(address, 4096).ToArray());

        public Task WriteBlocksAsync(IReadOnlyDictionary<int, byte[]> blocks, CancellationToken token)
        {
            foreach (var (address, block) in blocks) block.CopyTo(_radio.Stored.Image, address);
            return Changed("write");
        }

        public Task<byte[]?> GetChannelTagAsync(int number, CancellationToken token) =>
            Task.FromResult(_radio.Stored.Tags.GetValueOrDefault(number));

        public Task SetChannelTagAsync(int number, byte[]? tag, CancellationToken token)
        {
            if (_radio.Stored.FailTags) throw new IOException("no tag");
            if (tag == null) _radio.Stored.Tags.Remove(number);
            else _radio.Stored.Tags[number] = tag;
            return Changed("tag");
        }

        private Task Changed(string command)
        {
            var zones = _radio.Stored.Zones();
            _radio.Zones.Clear();
            _radio.Zones.AddRange(zones);
            _radio.Position = Math.Min(_radio.Position, _radio.Zones[_radio.Zone].Channels.Length - 1);
            _radio.CodeplugEdits++;
            return Log(command);
        }

        private Task Log(string command)
        {
            _radio.Commands.Enqueue(command);
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
