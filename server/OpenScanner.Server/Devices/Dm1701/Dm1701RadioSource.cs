using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using OpenScanner.Server.Audio;
using OpenScanner.Server.DSP;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;
using OpenScanner.Server.Services;
using Channel = OpenScanner.Server.Models.Channel;

namespace OpenScanner.Server.Devices.Dm1701;

/// <summary>
/// Uses a Baofeng DM-1701 running RadioFoundry as the scanner's receiver. The radio tunes, scans one of its zones and
/// decodes FM, DMR, P25 and NXDN by itself; this class follows what it does, records its audio and steers the scan.
///
/// <para>Everything that touches the radio or the current call runs on one loop. Commands from the API and messages
/// from the radio are queued to it, so there are no locks around the call state.</para>
///
/// <para>The radio is never allowed to transmit while connected: transmitting is blocked before anything else is sent,
/// and scanning doesn't start until the radio confirms it.</para>
/// </summary>
public class Dm1701RadioSource : BackgroundService, IRadioSource, IZoneReceiver, IGpsZoneReceiver
{
    internal const string ZoneSetting = "Dm1701Zone";
    private const string PreviousGpsZoneSetting = "Dm1701PreviousGpsZone";

    /// <summary>A recording ends this long after its last audio, so a reply lands in the same one.</summary>
    internal static readonly TimeSpan CallHang = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan CallInfoInterval = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan HealthInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan SkipInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan SweepTime = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan SweepPause = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan SweepStuck = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan SkipMargin = TimeSpan.FromMilliseconds(15);
    private static readonly TimeSpan SettleTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan SettlePoll = TimeSpan.FromMilliseconds(40);
    private static readonly TimeSpan MaxReconnectDelay = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan ReloadDelay = TimeSpan.FromMilliseconds(400);
    private const int ReloadAttempts = 3;
    private const int MaxPendingFrames = 50;    // 1 s of audio waiting for the status that says which channel it is
    private const int PreRollMaxBytes = 96000 * 2;

    private readonly IDm1701ClientFactory _factory;
    private readonly Dm1701ChannelSync _sync;
    private readonly ToneDetector _toneDetector;
    private readonly Mdc1200Decoder _mdc;
    private readonly IDatabase _db;
    private readonly IRecordingService _recording;
    private readonly IChannelService _channels;
    private readonly TimeProvider _time;
    private readonly bool _shared;
    private readonly ILogger<Dm1701RadioSource> _logger;
    private readonly Upsampler8To48 _upsampler = new();
    private readonly LinkedList<byte[]> _preRoll = new();
    private readonly ConcurrentDictionary<double, DateTimeOffset> _avoidUntil = new();

    // What the user asked for. Survives a reconnect.
    private volatile bool _enabled = true;
    private volatile TaskCompletionSource _enabledChanged = NewSignal();
    private double? _hold;

    private volatile ScannerState _state = new("IDLE", 0);
    private volatile IReadOnlyList<string> _zones = Array.Empty<string>();
    private volatile Session? _session;
    private int _zone = -1;
    private int _restarts;

    /// <inheritdoc />
    public event Action<ScannerState>? OnStateChanged;

    /// <inheritdoc />
    public event Action<CallLog>? OnNewLog;

    /// <inheritdoc />
    public event Action<AudioChunk>? OnAudio;

    /// <inheritdoc />
    public event Action<RadioEvent>? OnNewEvent;

    /// <summary>Initializes a new instance of the <see cref="Dm1701RadioSource"/> class.</summary>
    public Dm1701RadioSource(
        IDm1701ClientFactory factory,
        Dm1701ChannelSync sync,
        ToneDetector toneDetector,
        Mdc1200Decoder mdc,
        IDatabase db,
        IRecordingService recording,
        IChannelService channels,
        TimeProvider time,
        ILogger<Dm1701RadioSource> logger,
        ReceiverSetup? setup = null)
    {
        _shared = setup?.Both == true;
        _factory = factory;
        _sync = sync;
        _toneDetector = toneDetector;
        _mdc = mdc;
        _db = db;
        _recording = recording;
        _channels = channels;
        _time = time;
        _logger = logger;

        _recording.OnNewLog += log => OnNewLog?.Invoke(log);
        _toneDetector.OnToneDetected += tone => Post(s => OnTone(s, tone));
        _mdc.OnPacket += packet => Post(s => SetCallIds(s, packet.UnitId, null));
    }

    /// <summary>One connection to the radio, and the call it is receiving.</summary>
    private sealed class Session
    {
        public required IDm1701Client Client { get; init; }
        public required CancellationToken Token { get; init; }
        public Channel<Func<Session, Task>> Queue { get; } = System.Threading.Channels.Channel.CreateUnbounded<Func<Session, Task>>(
            new UnboundedChannelOptions { SingleReader = true });

        public List<ZoneChannel> Channels { get; set; } = new();
        public bool Ready { get; set; }

        /// <summary>Goes up when a zone has been read. Messages from before that describe the stepping, not a call.</summary>
        public volatile int Generation;
        public long? CodeplugEdits { get; set; }
        public Dm1701Status? Status { get; set; }
        public Call? Call { get; set; }
        public List<byte[]> Pending { get; } = new();

        /// <summary>Zone positions the radio's running scan leaves out.</summary>
        public HashSet<int> Skipped { get; } = new();

        /// <summary>Staying on one channel, or on none, because avoiding the others leaves nothing to scan.</summary>
        public bool Parked { get; set; }

        /// <summary>The channel it is parked on.</summary>
        public int? ParkedPosition { get; set; }

        /// <summary>How long the radio's scan listens to a channel at least.</summary>
        public TimeSpan Dwell { get; set; } = TimeSpan.FromMilliseconds(150);

        public DateTimeOffset NextSweep { get; set; }
        public DateTimeOffset LastSkip { get; set; }
        public DateTimeOffset LastHealth { get; set; }
        public DateTimeOffset LastCallInfo { get; set; }
        public Task? CallInfo { get; set; }
    }

    private sealed class Call
    {
        public required Channel Channel { get; init; }
        public required int Zone { get; init; }
        public required int Position { get; init; }
        public required DateTimeOffset LastActive { get; set; }
        public bool Recording { get; set; }
        public int? Source { get; set; }
        public int? Target { get; set; }
        public string? Tone { get; set; }
        public bool IsAnalog => Channel.Mode is "FM" or "NFM";
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private void Post(Action<Session> action) => Post(s => { action(s); return Task.CompletedTask; });

    private void Post(Func<Session, Task> action) => _session?.Queue.Writer.TryWrite(action);

    // ---------------------------------------------------------------- connection

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var delay = TimeSpan.FromSeconds(1);
        bool reportedMissing = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var changed = _enabledChanged;
                if (!_enabled)
                {
                    await changed.Task.WaitAsync(stoppingToken);
                    continue;
                }

                var client = _factory.Create();
                if (client == null)
                {
                    if (!reportedMissing) _logger.LogWarning("No DM-1701 in USB network mode found. Waiting for one.");
                    reportedMissing = true;
                    SetDisconnected();
                }
                else
                {
                    reportedMissing = false;
                    await using (client) await RunSessionAsync(client, stoppingToken);
                    delay = TimeSpan.FromSeconds(1);
                    if (!_enabled) continue;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                Interlocked.Increment(ref _restarts);
                _logger.LogWarning("DM-1701 connection lost: {Message}", ex.Message);
                _logger.LogDebug(ex, "DM-1701 connection lost");
                SetDisconnected();
                delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, MaxReconnectDelay.Ticks));
            }

            try { await Task.Delay(delay, _time, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }

    private void SetDisconnected() =>
        UpdateState(new ScannerState("IDLE", 0, ManualHoldFrequency: _hold, LastDetectedTone: _state.LastDetectedTone));

    private async Task RunSessionAsync(IDm1701Client client, CancellationToken stoppingToken)
    {
        using var ended = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var session = new Session { Client = client, Token = ended.Token };
        Task? reader = null;
        try
        {
            await client.ConnectAsync(ended.Token);
            await BlockTransmitAsync(session);

            reader = client.ReceiveAsync(
                status => Enqueue(session, s => OnStatusAsync(s, status)),
                audio => Enqueue(session, s => { OnAudioFrame(s, audio); return Task.CompletedTask; }),
                ended.Token);

            await ReadZonesAsync(session);
            _session = session;
            await client.SetAudioAsync(true, ended.Token);
            await StartListeningAsync(session);
            _logger.LogInformation("DM-1701 connected, scanning zone {Zone}", _zones[_zone]);

            while (_enabled && !ended.IsCancellationRequested)
            {
                while (session.Queue.Reader.TryRead(out var action)) await action(session);
                await OnTickAsync(session);
                if (reader.IsCompleted)
                {
                    await reader;
                    throw new IOException("The radio closed the connection.");
                }
                await WaitForWorkAsync(session);
            }
        }
        finally
        {
            _session = null;
            EndCall(session);
            await ReleaseAsync(session);
            await ended.CancelAsync();
            if (reader != null)
            {
                try { await reader; }
                catch (Exception ex) { _logger.LogDebug(ex, "Reader ended"); }
            }
            SetDisconnected();
        }
        stoppingToken.ThrowIfCancellationRequested();
    }

    private static void Enqueue(Session session, Func<Session, Task> message)
    {
        int generation = session.Generation;
        session.Queue.Writer.TryWrite(s => s.Generation == generation ? message(s) : Task.CompletedTask);
    }

    private async Task WaitForWorkAsync(Session s)
    {
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(s.Token);
        wait.CancelAfter(Tick);
        try { await s.Queue.Reader.WaitToReadAsync(wait.Token); }
        catch (OperationCanceledException) when (!s.Token.IsCancellationRequested) { /* time for a tick */ }
    }

    private static async Task BlockTransmitAsync(Session s)
    {
        await s.Client.BlockTransmitAsync(true, s.Token);
        var core = await s.Client.GetViewAsync("core", s.Token);
        if (Dm1701ChannelSync.Text(core, "txlim") != "block")
            throw new IOException("The radio didn't confirm that transmitting is blocked.");
    }

    /// <summary>Gives the radio back to its user: scan and transmit block off. Best effort, it may be gone.</summary>
    private async Task ReleaseAsync(Session s)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            await s.Client.ScanAsync(Dm1701Scan.Stop, timeout.Token);
            await s.Client.BlockTransmitAsync(false, timeout.Token);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not release the radio; restarting it allows transmitting again");
        }
    }

    // ---------------------------------------------------------------- zones

    /// <summary>Reads the zone names and the chosen zone's channels by stepping the radio through them.</summary>
    private async Task ReadZonesAsync(Session s)
    {
        await s.Client.ScanAsync(Dm1701Scan.Stop, s.Token);
        var core = await s.Client.GetViewAsync("core", s.Token);
        int current = core.GetProperty("zone_index").GetInt32();
        int count = core.GetProperty("zone_count").GetInt32();
        if (count == 0) throw new IOException("The radio has no zones.");

        var names = new List<string>();
        for (int zone = 0; zone < count; zone++)
        {
            var view = await GoToAsync(s, zone, 0) ?? throw new IOException($"The radio didn't go to zone {zone + 1}.");
            names.Add(Dm1701ChannelSync.Text(view, "zone_name"));
        }
        _zones = names;

        var saved = names.IndexOf(await _db.GetSettingAsync(ZoneSetting) ?? "");
        await LoadZoneAsync(s, saved >= 0 ? saved : Math.Clamp(current, 0, count - 1));
    }

    private async Task LoadZoneAsync(Session s, int zone)
    {
        s.Ready = false;
        EndCall(s);
        s.Skipped.Clear();

        var first = await GoToAsync(s, zone, 0) ?? throw new IOException($"The radio didn't go to zone {zone + 1}.");
        int size = first.GetProperty("zone_size").GetInt32();
        var list = new List<ZoneChannel>();
        for (int position = 0; position < size; position++)
        {
            var core = await GoToAsync(s, zone, position);
            if (core == null)
            {
                _logger.LogWarning("Zone {Zone}: the radio didn't go to position {Position}; skipped", _zones[zone], position + 1);
                continue;
            }
            var channel = await s.Client.GetViewAsync("channel", s.Token);
            int number = core.Value.GetProperty("channel_number").GetInt32();
            var entry = Dm1701ChannelSync.FromViews(core.Value, channel);
            if (entry.Mode == "P25") entry.Tone = Dm1701Codeplug.NacLabel(await s.Client.GetChannelTagAsync(number, s.Token));
            list.Add(new ZoneChannel(position, entry, number));
        }

        await _sync.ApplyAsync(list);
        _channels.ReloadChannels();
        s.Channels = list;
        _zone = zone;
        s.Status = null;
        s.CodeplugEdits = null;
        s.Generation++;
        s.Ready = true;
    }

    /// <summary>Selects a channel and waits until the radio is on it. Returns its core view, or null if it never got there.</summary>
    private async Task<JsonElement?> GoToAsync(Session s, int zone, int position)
    {
        await s.Client.SelectAsync(zone, position, s.Token);
        var until = _time.GetUtcNow() + SettleTimeout;
        while (_time.GetUtcNow() < until)
        {
            var core = await s.Client.GetViewAsync("core", s.Token);
            if (core.GetProperty("vfo").GetInt32() == 0 && core.GetProperty("zone_index").GetInt32() == zone && core.GetProperty("zone_pos").GetInt32() == position) return core;
            await Task.Delay(SettlePoll, _time, s.Token);
        }
        return null;
    }

    /// <inheritdoc />
    public string ReceiverName => "DM-1701";

    /// <inheritdoc />
    public IReadOnlyList<string> Zones => _zones;

    /// <inheritdoc />
    public int? CurrentZone => _zone >= 0 ? _zone : null;

    /// <inheritdoc />
    public async Task<bool> SetZoneAsync(int index)
    {
        var zones = _zones;
        if (index < 0 || index >= zones.Count || _session is not { } session) return false;
        await _db.SetSettingAsync(ZoneSetting, zones[index]);

        var done = NewSignal();
        session.Queue.Writer.TryWrite(async s =>
        {
            try
            {
                _hold = null;
                await LoadZoneAsync(s, index);
                await StartListeningAsync(s);
                done.TrySetResult();
            }
            catch (Exception ex)
            {
                done.TrySetException(ex);
                throw;
            }
        });
        // A session that ends first never runs the action; the next one uses the saved zone.
        await Task.WhenAny(done.Task, Task.Delay(Timeout.Infinite, session.Token)).ConfigureAwait(false);
        if (done.Task.IsCompleted) await done.Task;
        return true;
    }

    public async Task RestoreGpsZoneAsync()
    {
        if (_session is not { Client.RadioIdentity: { } identity }) return;
        var key = PreviousGpsZoneSetting + ":" + identity;
        var previous = await _db.GetSettingAsync(key);
        if (string.IsNullOrEmpty(previous)) return;

        var zones = Zones;
        if (CurrentZone is int current && current < zones.Count &&
            zones[current].Equals("GPS", StringComparison.OrdinalIgnoreCase))
        {
            var index = zones.ToList().IndexOf(previous);
            if (index >= 0 && !await SetZoneAsync(index)) return;
        }
        await _db.SetSettingAsync(key, "");
    }

    /// <summary>Updates the GPS zone, preserving radio records not created by OpenScanner.</summary>
    public async Task<(int Count, int Capacity)> UpdateGpsZoneAsync(IReadOnlyList<Channel> channels)
    {
        if (_session is not { } session) throw new InvalidOperationException("The radio isn't connected.");
        var done = new TaskCompletionSource<(int, int)>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!session.Queue.Writer.TryWrite(async s =>
        {
            try
            {
                var identity = s.Client.RadioIdentity;
                if (string.IsNullOrWhiteSpace(identity)) throw new InvalidOperationException("The radio's stable USB identity is unavailable; its GPS zone was not changed.");
                var key = "Dm1701GpsOwned:" + identity;
                var json = await _db.GetSettingAsync(key);
                var previous = json == null ? new List<Dm1701Codeplug.GpsOwned>() : JsonSerializer.Deserialize<List<Dm1701Codeplug.GpsOwned>>(json)
                    ?? throw new InvalidOperationException("GPS ownership data is invalid; the radio was not changed.");
                var result = await new Dm1701Codeplug(s.Client, s.Token).SyncGpsZoneAsync(channels, previous);
                await _db.SetSettingAsync(key, JsonSerializer.Serialize(result.Owned));
                if (result.Changed || _zone < 0 || _zone >= _zones.Count || _zones[_zone] != result.ZoneName)
                {
                    if (CurrentZone is int current && current < _zones.Count &&
                        !_zones[current].Equals("GPS", StringComparison.OrdinalIgnoreCase))
                        await _db.SetSettingAsync(PreviousGpsZoneSetting + ":" + identity, _zones[current]);
                    await _db.SetSettingAsync(ZoneSetting, result.ZoneName);
                    await Task.Delay(ReloadDelay, _time, s.Token);
                    await ReadZonesAsync(s);
                    await StartListeningAsync(s);
                }
                done.TrySetResult((result.Count, result.Capacity));
            }
            catch (Dm1701EditException ex) { done.TrySetException(ex); }
            catch (Exception ex) { done.TrySetException(ex); throw; }
        })) throw new InvalidOperationException("The radio isn't connected.");
        await Task.WhenAny(done.Task, Task.Delay(Timeout.Infinite, session.Token));
        if (!done.Task.IsCompleted) throw new InvalidOperationException("The radio disconnected while updating the GPS zone.");
        return await done.Task;
    }

    // ---------------------------------------------------------------- editing the radio's channels

    /// <inheritdoc />
    public bool ChangesRadio(Channel stored, Channel channel) => Dm1701Codeplug.Differs(stored, channel);

    /// <inheritdoc />
    public Task<string?> SaveChannelAsync(Channel? stored, Channel channel) => EditAsync(async s =>
    {
        if (s.Channels.Any(c => Dm1701ChannelSync.SameFrequency(c.Channel.Frequency, channel.Frequency))
            && (stored == null || !Dm1701ChannelSync.SameFrequency(stored.Frequency, channel.Frequency)))
            throw new Dm1701EditException("This zone already has a channel on that frequency.");

        channel.Receiver = Channel.OnDm1701;
        var codeplug = new Dm1701Codeplug(s.Client, s.Token);
        if (stored == null)
        {
            await codeplug.AddAsync(_zone, _zones[_zone], channel);
            channel.Id = await _db.AddChannelAsync(channel);
        }
        else
        {
            var listed = Listed(s, stored);
            await codeplug.UpdateAsync(listed.Number, listed.Channel, channel);
            await _db.UpdateChannelAsync(channel);      // before the list is read again, so the notes move to a new frequency
        }
        return list => list.Any(c => !Dm1701Codeplug.Differs(c, channel));
    });

    /// <inheritdoc />
    public Task<string?> DeleteChannelAsync(Channel stored) => EditAsync(async s =>
    {
        var listed = Listed(s, stored);
        await new Dm1701Codeplug(s.Client, s.Token).DeleteAsync(_zone, _zones[_zone], listed.Number, listed.Channel);
        int left = s.Channels.Count(c => c.Number != listed.Number);
        return list => list.Count() == left;
    });

    /// <inheritdoc />
    public bool HasSdr => false;

    /// <inheritdoc />
    public Task<string?> TakeChannelAsync(Channel channel) => EditAsync(async s =>
    {
        if (!InZone(s, channel.Frequency)) await new Dm1701Codeplug(s.Client, s.Token).AddAsync(_zone, _zones[_zone], channel);
        channel.Receiver = Channel.OnDm1701;
        await _db.UpdateChannelAsync(channel);
        return list => list.Any(c => Dm1701ChannelSync.SameFrequency(c.Frequency, channel.Frequency));
    });

    /// <inheritdoc />
    public async Task RelistAsync(double frequency)
    {
        if (_session is { } session && InZone(session, frequency))
            await EditAsync(_ => Task.FromResult<Func<IEnumerable<Channel>, bool>>(_ => true));
    }

    private static bool InZone(Session s, double frequency) =>
        s.Channels.Any(c => Dm1701ChannelSync.SameFrequency(c.Channel.Frequency, frequency));

    private static ZoneChannel Listed(Session s, Channel stored) =>
        s.Channels.FirstOrDefault(c => Dm1701ChannelSync.SameFrequency(c.Channel.Frequency, stored.Frequency))
        ?? throw new Dm1701EditException("The radio's zone has no such channel.");

    /// <summary>
    /// Runs an edit between two scans, then reads the zone again until it shows the result. Returns what went wrong, or null.
    /// </summary>
    private async Task<string?> EditAsync(Func<Session, Task<Func<IEnumerable<Channel>, bool>>> edit)
    {
        const string gone = "The radio isn't connected.";
        if (_session is not { } session) return gone;
        var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Queue.Writer.TryWrite(async s =>
        {
            try
            {
                var isResult = await edit(s);
                for (int attempt = 0; ; attempt++)
                {
                    await Task.Delay(ReloadDelay, _time, s.Token);      // the radio takes up its new channels a moment later
                    await LoadZoneAsync(s, _zone);
                    if (isResult(s.Channels.Select(c => c.Channel))) break;
                    if (attempt == ReloadAttempts) throw new IOException("The radio doesn't show the change.");
                }
                await StartListeningAsync(s);
                done.TrySetResult(null);
            }
            catch (Dm1701EditException ex)
            {
                done.TrySetResult(ex.Message);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Editing the radio's channels failed");
                done.TrySetResult($"{ex.Message} OpenScanner reads the radio's channels again; check them.");
                throw;      // reconnect: what is on the radio counts
            }
        });
        await Task.WhenAny(done.Task, Task.Delay(Timeout.Infinite, session.Token)).ConfigureAwait(false);
        return done.Task.IsCompleted ? await done.Task : gone;
    }

    // ---------------------------------------------------------------- scan and hold

    /// <summary>Holds the held channel, or scans the zone.</summary>
    private async Task StartListeningAsync(Session s)
    {
        s.Skipped.Clear();
        s.Parked = false;
        if (_hold is double freq && s.Channels.FirstOrDefault(c => Dm1701ChannelSync.SameFrequency(c.Channel.Frequency, freq)) is { } held)
        {
            await s.Client.ScanAsync(Dm1701Scan.Stop, s.Token);
            await s.Client.SelectAsync(_zone, held.Position, s.Token);
            UpdateState(Idle() with { Status = "MONITORING", ManualHoldFrequency = freq, CurrentFrequency = freq, CurrentChannel = Describe(held.Channel) });
            return;
        }

        _hold = null;
        await s.Client.ScanAsync(Dm1701Scan.Stop, s.Token);
        var open = OpenPositions(s);
        if (open.Count <= 1)
        {
            // The radio's scan needs two channels.
            s.Parked = true;
            s.ParkedPosition = open.Count == 1 ? open[0] : null;
            if (s.ParkedPosition is int only) await s.Client.SelectAsync(_zone, only, s.Token);
            UpdateState(Idle());
            return;
        }
        if (s.Channels.Count > 0) await s.Client.SelectAsync(_zone, s.Channels[0].Position, s.Token);
        await Task.Delay(SettlePoll, _time, s.Token);
        await s.Client.ScanAsync(Dm1701Scan.Zone, s.Token);
        UpdateState(Idle());
    }

    private ScannerState Idle() => new(
        "SCANNING", 0, IsHardwareConnected: true, DeviceName: ReceiverName, DevicePort: "USB",
        LastDetectedTone: _state.LastDetectedTone);

    private List<int> OpenPositions(Session s) => s.Channels.Where(c => !IsAvoided(c.Channel)).Select(c => c.Position).ToList();

    /// <summary>Makes the radio's scan leave out exactly the avoided channels.</summary>
    private async Task ApplyAvoidsAsync(Session s)
    {
        var open = OpenPositions(s);
        bool parked = open.Count <= 1;
        if (parked != s.Parked
            || (parked && s.ParkedPosition != (open.Count == 1 ? open[0] : null))
            || open.Any(s.Skipped.Contains))        // the radio forgets its skips only when the scan stops
        {
            await StartListeningAsync(s);
            return;
        }
        if (!parked && s.Skipped.Count < s.Channels.Count - open.Count) await SweepAsync(s, open);
    }

    /// <summary>
    /// Skips avoided channels as the scan passes them. The radio can only skip the channel it is on, so the skip counts
    /// only if it was confirmed before the scan can have moved on: the channel was not yet there at the read before, and
    /// the scan stays at least <see cref="Session.Dwell"/>. Otherwise it may have hit a wanted channel, and the scan is
    /// started again.
    /// </summary>
    private async Task SweepAsync(Session s, List<int> open)
    {
        var start = _time.GetUtcNow();
        if (start < s.NextSweep) return;
        var lastMove = start;
        int? previous = null;
        DateTimeOffset previousRead = default;
        while (s.Skipped.Count < s.Channels.Count - open.Count)
        {
            var read = _time.GetUtcNow();
            if (read - start > SweepTime || read - lastMove > SweepStuck) break;    // stuck: receiving a call
            var core = await s.Client.GetViewAsync("core", s.Token);
            int position = core.GetProperty("zone_pos").GetInt32();
            bool arrived = previous is int p && p != position;
            if (arrived) lastMove = read;
            if (arrived && !open.Contains(position) && !s.Skipped.Contains(position)
                && _time.GetUtcNow() - previousRead < s.Dwell - SkipMargin * 2)
            {
                await s.Client.ScanAsync(Dm1701Scan.Skip, s.Token);
                if (_time.GetUtcNow() - previousRead >= s.Dwell - SkipMargin)
                {
                    await StartListeningAsync(s);
                    break;
                }
                s.Skipped.Add(position);
                previous = null;        // the skip itself moved the scan
                continue;
            }
            previous = position;
            previousRead = read;
        }
        s.NextSweep = _time.GetUtcNow() + SweepPause;
    }

    private bool IsAvoided(Channel channel)
    {
        var now = _time.GetUtcNow();
        if (_avoidUntil.Any(a => Dm1701ChannelSync.SameFrequency(a.Key, channel.Frequency) && a.Value > now)) return true;
        // Channels that an SDR beside the radio listens to are left out of the radio's scan.
        return Stored(channel.Frequency) is { } stored && (stored.EffectiveAvoid || (_shared && !stored.IsOnRadio));
    }

    private Channel? Stored(double frequency) =>
        _channels.Channels.FirstOrDefault(c => Dm1701ChannelSync.SameFrequency(c.Frequency, frequency));

    /// <summary>
    /// The channel as the radio names it, with the notes kept in OpenScanner. Several of a zone's channels can share a
    /// frequency, and the stored list has only one of them.
    /// </summary>
    private Channel Describe(Channel radio)
    {
        if (Stored(radio.Frequency) is not { } stored) return radio;
        if (stored.AlphaTag == radio.AlphaTag) return stored;
        return new Channel(radio.Frequency, radio.AlphaTag, stored.Description, radio.Mode, stored.Type, radio.Tone, stored.Tag, stored.License,
            stored.Avoid, radio.DmrSlot, radio.DmrColorCode)
        {
            Id = stored.Id, City = stored.City, State = stored.State, Lat = stored.Lat, Lon = stored.Lon, Bandwidth = radio.Bandwidth, Receiver = Channel.OnDm1701,
        };
    }

    // ---------------------------------------------------------------- messages from the radio

    private async Task OnStatusAsync(Session s, Dm1701Status status)
    {
        if (!s.Ready) return;
        s.CodeplugEdits ??= status.CodeplugEdits;
        if (status.CodeplugEdits != s.CodeplugEdits) throw new IOException("The radio's channels changed; reading them again.");
        s.Status = status;

        if (s.Call is { } call && (call.Zone != status.Zone || call.Position != status.Position)) EndCall(s);

        if (!status.Receiving)
        {
            s.Pending.Clear();
            if (s.Call == null && _hold == null)
                UpdateState(_state with { Status = "SCANNING", CurrentFrequency = status.RxHz / 1e6, SignalStrength = 0, CurrentSignalDb = status.RssiDbm });
            else
                UpdateState(_state with { SignalStrength = Strength(status.RssiDbm), CurrentSignalDb = status.RssiDbm });
            return;
        }

        if (s.Call == null)
        {
            var radio = status.Zone == _zone ? s.Channels.FirstOrDefault(c => c.Position == status.Position)?.Channel : null;
            var channel = Describe(radio ?? new Channel(status.RxHz / 1e6, status.ChannelName, "", "NFM"));
            if (_hold == null && IsAvoided(channel))
            {
                await SkipAsync(s, status.Position);
                return;
            }
            StartCall(s, status, channel);
        }

        s.Call!.LastActive = _time.GetUtcNow();
        UpdateState(_state with { SignalStrength = Strength(status.RssiDbm), CurrentSignalDb = status.RssiDbm });
    }

    /// <summary>Signal level as 0-100: -120 dBm is nothing, -60 dBm is full scale.</summary>
    private static double Strength(double dbm) => Math.Clamp((dbm + 120) / 60 * 100, 0, 100);

    /// <summary>Skips the channel the scan has stopped on.</summary>
    private async Task SkipAsync(Session s, int position)
    {
        s.Pending.Clear();
        if (s.Parked) return;
        var now = _time.GetUtcNow();
        if (now - s.LastSkip < SkipInterval) return;
        s.LastSkip = now;
        s.Skipped.Add(position);
        await s.Client.ScanAsync(Dm1701Scan.Skip, s.Token);
    }

    private void StartCall(Session s, Dm1701Status status, Channel channel)
    {
        s.Call = new Call { Channel = channel, Zone = status.Zone, Position = status.Position, LastActive = _time.GetUtcNow() };
        s.LastCallInfo = default;
        _upsampler.Reset();
        UpdateState(_state with
        {
            Status = _hold != null ? "MONITORING" : "RECEIVING",
            CurrentFrequency = channel.Frequency,
            CurrentChannel = channel,
            SourceID = null,
            TargetID = null,
            SpeakerChain = null,
            EncryptedCall = null,
            IsAudioStreaming = true,
        });

        foreach (var frame in s.Pending) PlayFrame(s.Call, frame);
        s.Pending.Clear();
    }

    private void OnAudioFrame(Session s, byte[] pcm8k)
    {
        if (!s.Ready) return;
        // Audio can arrive up to 250 ms before the status that says which channel it is from.
        if (s.Call == null)
        {
            if (s.Pending.Count == MaxPendingFrames) s.Pending.RemoveAt(0);
            s.Pending.Add(pcm8k);
            return;
        }
        s.Call.LastActive = _time.GetUtcNow();
        PlayFrame(s.Call, pcm8k);
    }

    private void PlayFrame(Call call, byte[] pcm8k)
    {
        var chunk = _upsampler.Process(pcm8k);
        if (!call.Recording)
        {
            call.Recording = true;
            lock (_preRoll) _preRoll.Clear();
            _recording.StartParallelRecording(call.Channel, call.Source, call.Target, null);
        }
        OnAudio?.Invoke(AudioChunk.Mono48k(chunk));
        _recording.ProcessAudio(call.Channel.Frequency, chunk);
        if (call.IsAnalog)
        {
            _toneDetector.ProcessAudio(chunk);
            _mdc.ProcessAudio(chunk);
        }

        lock (_preRoll)
        {
            _preRoll.AddLast(chunk);
            while (_preRoll.Count * chunk.Length > PreRollMaxBytes) _preRoll.RemoveFirst();
        }
    }

    private void EndCall(Session s)
    {
        s.Pending.Clear();
        if (s.Call is not { } call) return;
        s.Call = null;
        if (call.Recording) _recording.StopParallelRecording(call.Channel.Frequency, call.Tone);
        lock (_preRoll) _preRoll.Clear();
        UpdateState(_state with
        {
            Status = _hold != null ? "MONITORING" : "SCANNING",
            CurrentChannel = _hold != null ? _state.CurrentChannel : null,
            SourceID = null,
            TargetID = null,
            SpeakerChain = null,
            EncryptedCall = null,
            IsAudioStreaming = false,
            SignalStrength = 0,
        });
    }

    // ---------------------------------------------------------------- periodic work

    private async Task OnTickAsync(Session s)
    {
        var now = _time.GetUtcNow();
        if (s.Call is { } avoided && _hold == null && IsAvoided(avoided.Channel))
        {
            EndCall(s);
            if (s.Status?.Receiving == true) await SkipAsync(s, avoided.Position);
        }
        else if (s.Call is { } call)
        {
            // The status only comes when something changes, so a steady signal is still "receiving".
            if (s.Status?.Receiving == true) call.LastActive = now;
            if (now - call.LastActive >= CallHang) EndCall(s);
            else if (!call.IsAnalog && s.Status?.Receiving == true) RequestCallInfo(s, call, now);
        }
        else if (s.Status is { Receiving: true } status && _hold == null)
        {
            // Still on an avoided channel: the skip was lost, or sent before the radio stopped there.
            await OnStatusAsync(s, status);
        }
        else if (_hold == null)
        {
            await ApplyAvoidsAsync(s);
        }

        if (now - s.LastHealth >= HealthInterval)
        {
            // Also how a lost radio is noticed: the request fails.
            bool first = s.LastHealth == default;
            s.LastHealth = now;
            var features = await s.Client.GetViewAsync("features", s.Token);
            if (features.TryGetProperty("set.scan_dwell_ms", out var dwell)) s.Dwell = TimeSpan.FromMilliseconds(dwell.GetInt32());
            if (!first && _hold == null && !s.Parked && s.Call == null && Dm1701ChannelSync.Text(features, "scan") == "off")
            {
                _logger.LogInformation("The radio's scan had stopped; starting it again");
                await StartListeningAsync(s);
            }
        }
    }

    private void RequestCallInfo(Session s, Call call, DateTimeOffset now)
    {
        if (s.CallInfo is { IsCompleted: false } || now - s.LastCallInfo < CallInfoInterval) return;
        s.LastCallInfo = now;
        s.CallInfo = ReadCallInfoAsync(s, call);
    }

    private async Task ReadCallInfoAsync(Session s, Call call)
    {
        try
        {
            bool p25 = call.Channel.Mode == "P25";
            if (!p25 && call.Channel.Mode != "DMR") return;
            var view = await s.Client.GetViewAsync(p25 ? "p25" : "dmr_call", s.Token);
            var prefix = p25 ? "p25." : "call.";
            if (p25 && Number(view, "p25.rx") is null) return;      // the last call's IDs, not this one's
            var (source, target) = (Number(view, prefix + "src"), Number(view, prefix + "dst"));
            bool encrypted = Number(view, p25 ? "p25.enc" : "call.encrypted") != null;
            bool played = p25 ? Number(view, "p25.played") != null : call.Recording;
            s.Queue.Writer.TryWrite(session =>
            {
                if (!ReferenceEquals(session.Call, call)) return Task.CompletedTask;
                SetCallIds(session, source, target);
                var label = encrypted && !played ? $"{call.Channel.Mode} encrypted" : null;
                if (_state.EncryptedCall != label) UpdateState(_state with { EncryptedCall = label });
                return Task.CompletedTask;
            });
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not read the call's IDs");
        }
    }

    /// <summary>A view's number, or null when it is missing or zero (the radio's "not known").</summary>
    private static int? Number(JsonElement view, string key) =>
        view.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) && n != 0 ? n : null;

    private void SetCallIds(Session s, int? source, int? target)
    {
        if (s.Call is not { } call) return;
        if ((source ?? call.Source) == call.Source && (target ?? call.Target) == call.Target) return;
        call.Source = source ?? call.Source;
        call.Target = target ?? call.Target;
        if (call.Recording)
        {
            _recording.UpdateSourceTarget(call.Channel.Frequency, source, target);
            if (source is int speaker) _recording.AppendSpeaker(call.Channel.Frequency, speaker);
        }
        UpdateState(_state with { SourceID = call.Source, TargetID = call.Target });
    }

    private void OnTone(Session s, FireToneSet tone)
    {
        if (s.Call is not { } call) return;
        call.Tone = tone.Name;
        UpdateState(_state with { LastDetectedTone = tone.Name });
        var e = new RadioEvent
        {
            Id = Guid.NewGuid().ToString(),
            Timestamp = _time.GetUtcNow().UtcDateTime.ToString("o"),
            Type = "TONE_OUT",
            Label = tone.Name,
            ToneA = tone.FrequencyA,
            ToneB = tone.FrequencyB,
            Frequency = call.Channel.Frequency,
            AlphaTag = call.Channel.AlphaTag,
            TransmissionId = _recording.RecordingIdFor(call.Channel.Frequency),
        };
        _db.AddRadioEventAsync(e).ContinueWith(
            t => _logger.LogError(t.Exception, "Failed to persist radio event"), TaskContinuationOptions.OnlyOnFaulted);
        OnNewEvent?.Invoke(e);
    }

    // ---------------------------------------------------------------- IRadioSource

    private void UpdateState(ScannerState state)
    {
        if (_state == state) return;
        _state = state;
        OnStateChanged?.Invoke(state);
    }

    /// <inheritdoc />
    public ScannerState GetState() => _state;

    /// <inheritdoc />
    public RadioDiagnostics GetDiagnostics() => new(Volatile.Read(ref _restarts), 0);

    /// <inheritdoc />
    public void ReloadChannels() => _channels.ReloadChannels();

    /// <inheritdoc />
    public void Start() => SetEnabled(true);

    /// <inheritdoc />
    public void Stop() => SetEnabled(false);

    private void SetEnabled(bool enabled)
    {
        _enabled = enabled;
        Interlocked.Exchange(ref _enabledChanged!, NewSignal())!.TrySetResult();
    }

    /// <inheritdoc />
    public void HoldFrequency(double freq) => Post(async s =>
    {
        if (!s.Channels.Any(c => Dm1701ChannelSync.SameFrequency(c.Channel.Frequency, freq))) return;
        // Holding the channel that is being received must not cut the call in two.
        bool receiving = s.Call != null && Dm1701ChannelSync.SameFrequency(s.Call.Channel.Frequency, freq);
        _hold = freq;
        if (receiving)
        {
            await s.Client.ScanAsync(Dm1701Scan.Stop, s.Token);
            UpdateState(_state with { Status = "MONITORING", ManualHoldFrequency = freq });
            return;
        }
        EndCall(s);
        await StartListeningAsync(s);
    });

    /// <inheritdoc />
    public void ResumeScan() => Post(async s =>
    {
        _hold = null;
        EndCall(s);
        await StartListeningAsync(s);
    });

    /// <inheritdoc />
    public void AvoidFrequency(double freq, double durationSeconds)
    {
        _avoidUntil[freq] = _time.GetUtcNow().AddSeconds(durationSeconds);
        Post(async s =>
        {
            if (s.Call is not { } call || !Dm1701ChannelSync.SameFrequency(call.Channel.Frequency, freq)) return;
            EndCall(s);
            if (_hold == null && s.Status?.Receiving == true) await SkipAsync(s, call.Position);
        });
    }

    /// <inheritdoc />
    public byte[][] GetPreRollBuffer()
    {
        lock (_preRoll) return _preRoll.ToArray();
    }

    // The radio has its own squelch and gain, and no IQ output: these do nothing, and the client hides them.

    /// <inheritdoc />
    public bool Monitor(double frequency, TimeSpan duration) => false;

    /// <inheritdoc />
    public void SetSquelch(double db) { }

    /// <inheritdoc />
    public void SetGain(double db) { }

    /// <inheritdoc />
    public void SetPpm(double ppm) { }

    /// <inheritdoc />
    public void StartDebugSpectrum(double freq, double? gain = null, string? deviceId = null) { }

    /// <inheritdoc />
    public void StartDumping(string label) { }

    /// <inheritdoc />
    public void StopDumping() { }
}
