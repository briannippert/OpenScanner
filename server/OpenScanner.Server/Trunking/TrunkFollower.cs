using System.Collections.Concurrent;
using OpenScanner.Server.Devices;
using OpenScanner.Server.Models;
using OpenScanner.Server.Services;

namespace OpenScanner.Server.Trunking;

/// <summary>
/// Follows the calls of one trunked system. The control channel's decoder reports announcements on
/// its own thread; <see cref="Update"/>, on the capture thread, opens and closes a pipeline for each call.
/// </summary>
internal sealed class TrunkFollower : IDisposable
{
    /// <summary>Each call runs its own decoder, so a busy system could swamp a small computer.</summary>
    internal const int MaxCalls = 8;

    // Control channels repeat a call's announcement about once a second while it lasts.
    private static readonly TimeSpan GrantLife = TimeSpan.FromSeconds(4);
    // The captured history can hold the end of the frequency's previous call.
    private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(1.5);

    internal sealed class Call(Channel channel, int talkgroup, ChannelPipeline pipeline)
    {
        public Channel Channel { get; } = channel;
        public int Talkgroup { get; } = talkgroup;
        public ChannelPipeline Pipeline { get; } = pipeline;
        public int? Source { get; set; }
        public long StartedAt { get; init; }
        public long GrantedAt { get; set; }
        public volatile bool Ended;
    }

    private readonly Func<Channel, ChannelPipeline> _open;
    private readonly Action<Call> _closed;
    private readonly TimeProvider _time;
    private readonly double _centreMHz;
    private readonly HashSet<int> _wanted;
    private readonly bool _hasKeys;
    private readonly HashSet<long> _ownChannels;
    private readonly ConcurrentDictionary<double, int> _heard;

    private readonly ConcurrentQueue<TrunkGrant> _grants = new();
    private readonly object _lock = new();
    private readonly Dictionary<(long Hz, int? Slot), Call> _calls = [];
    private readonly Dictionary<TrunkGrant, long> _seen = [];
    private readonly ConcurrentDictionary<int, long> _encrypted = new();
    private readonly SortedSet<double> _outside = [];
    private int _followed, _missed;
    private bool _disposed;

    public Channel System { get; }
    public P25TrunkParser Parser { get; }

    /// <param name="system">The control channel.</param>
    /// <param name="centreMHz">The centre of the capture the calls are received from.</param>
    /// <param name="otherChannels">Channels this SDR already receives, whose calls are theirs.</param>
    /// <param name="heard">Calls heard about on each frequency, kept between captures.</param>
    /// <param name="open">Creates and starts the pipeline for a call.</param>
    /// <param name="closed">Told of each call that ends, before its pipeline is disposed.</param>
    /// <param name="time">The clock. Replaced by tests.</param>
    public TrunkFollower(Channel system, double centreMHz, IEnumerable<Channel> otherChannels,
        ConcurrentDictionary<double, int> heard, Func<Channel, ChannelPipeline> open, Action<Call> closed, TimeProvider? time = null)
    {
        System = system;
        _centreMHz = centreMHz;
        _heard = heard;
        _open = open;
        _closed = closed;
        _time = time ?? TimeProvider.System;
        Parser = new P25TrunkParser(_time);
        _wanted = [.. P25SettingsValidator.ParseTalkgroups(system.P25Talkgroups) ?? []];
        _hasKeys = system.EncryptionKeys is { Count: > 0 };
        _ownChannels = [.. otherChannels.Select(c => Hz(c.Frequency))];
    }

    private static long Hz(double mhz) => (long)Math.Round(mhz * 1e6);

    /// <summary>Takes a line the control channel's decoder printed.</summary>
    public void OnControlLine(string line)
    {
        lock (Parser)
            foreach (var grant in Parser.Parse(line)) _grants.Enqueue(grant);
    }

    /// <summary>The calls being received.</summary>
    public Call[] Calls { get { lock (_lock) return [.. _calls.Values]; } }

    /// <summary>Opens pipelines for calls announced since last time, and closes finished ones.</summary>
    /// <returns>The new calls, which still need the captured history.</returns>
    public IReadOnlyList<Call> Update()
    {
        List<Call>? opened = null;
        lock (_lock)
        {
            if (_disposed) return [];
            while (_grants.TryDequeue(out var grant))
                if (Handle(grant) is { } call) (opened ??= []).Add(call);

            foreach (var (key, call) in _calls)
                if (call.Ended || (_time.GetElapsedTime(call.GrantedAt) > GrantLife && !call.Pipeline.IsActive)) Close(key, call);

            opened?.RemoveAll(c => !_calls.ContainsValue(c));
        }
        return opened ?? (IReadOnlyList<Call>)[];
    }

    private Call? Handle(TrunkGrant grant)
    {
        if (_wanted.Count > 0 && !_wanted.Contains(grant.Talkgroup)) return null;

        long now = _time.GetTimestamp();
        var key = (grant.FrequencyHz, grant.Slot);
        double frequency = grant.FrequencyHz / 1e6;

        // Only some messages say whether a call is encrypted, so remember it while it is repeated.
        if (grant.Encrypted == false) _encrypted.TryRemove(grant.Talkgroup, out _);
        bool encrypted = grant.Encrypted
            ?? (_encrypted.TryGetValue(grant.Talkgroup, out long at) && _time.GetElapsedTime(at, now) < GrantLife);
        if (encrypted) _encrypted[grant.Talkgroup] = now;
        if (encrypted && !_hasKeys)
        {
            // The frequency has moved on to this call.
            if (_calls.TryGetValue(key, out var replaced) && replaced.Talkgroup != grant.Talkgroup) Close(key, replaced);
            return null;
        }

        var id = grant with { Source = null, Encrypted = null };
        bool isNew = !_seen.TryGetValue(id, out long seen) || _time.GetElapsedTime(seen, now) > GrantLife;
        if (_seen.Count > 500)
            foreach (var old in _seen.Where(s => _time.GetElapsedTime(s.Value, now) > GrantLife).Select(s => s.Key).ToList()) _seen.Remove(old);
        _seen[id] = now;
        if (isNew) _heard.AddOrUpdate(frequency, 1, (_, n) => n + 1);

        if (_calls.TryGetValue(key, out var current))
        {
            if (current.Talkgroup == grant.Talkgroup && !current.Ended)
            {
                current.GrantedAt = now;
                current.Source = grant.Source ?? current.Source;
                return null;
            }
            Close(key, current);
        }

        if (_ownChannels.Contains(grant.FrequencyHz)) return null;
        if (!TrunkWindow.Contains(_centreMHz, frequency))
        {
            if (isNew) { _missed++; _outside.Add(frequency); }
            return null;
        }
        if (_calls.Count >= MaxCalls)
        {
            if (isNew) _missed++;
            return null;
        }

        var channel = CallChannel(grant, frequency);
        // Phase 2 voice can't be unscrambled before the system's IDs are in. They repeat every second or so.
        if (grant.Slot != null && P25SettingsValidator.ScramblerId(channel) == null) return null;

        var call = new Call(channel, grant.Talkgroup, _open(channel)) { StartedAt = now, GrantedAt = now, Source = grant.Source };
        _calls[key] = call;
        _followed++;
        return call;
    }

    private Channel CallChannel(TrunkGrant grant, double frequency)
    {
        var channel = System.MemberwiseCloneChannel();
        channel.TrunkSystem = System;
        channel.P25Trunking = false;
        // Live audio and recordings are kept apart by frequency, and two Phase 2 calls can share
        // one. A tenth of a hertz separates them and makes no difference to reception.
        channel.Frequency = frequency + (grant.Slot == 2 ? 1e-7 : 0);
        channel.P25Phase = grant.Slot == null ? null : 2;
        channel.P25Slot = grant.Slot;
        lock (Parser)
        {
            channel.P25Wacn = Parser.Wacn;
            channel.P25SystemId = Parser.SystemId;
            if (Parser.Nac != null) channel.Tone = Parser.Nac;
        }
        return channel;
    }

    private Call? Find(Channel channel)
    {
        lock (_lock) return _calls.Values.FirstOrDefault(c => ReferenceEquals(c.Channel, channel));
    }

    /// <summary>
    /// Matches IDs heard with the voice to the call that was announced. Returns null if they belong
    /// to another call, and otherwise the IDs to record.
    /// </summary>
    public (int? Source, int Talkgroup)? Identify(Channel channel, int? source, int? talkgroup)
    {
        if (Find(channel) is not { Ended: false } call) return null;
        if (talkgroup is int heard && heard != call.Talkgroup)
        {
            // Another call took the frequency and its announcement was missed.
            if (_time.GetElapsedTime(call.StartedAt) > SettleTime) call.Ended = true;
            return null;
        }
        call.Source = source ?? call.Source;
        return (call.Source, call.Talkgroup);
    }

    /// <summary>The voice turned out to be encrypted: stop following this call, so it doesn't hold a decoder.</summary>
    public void OnEncrypted(Channel channel)
    {
        if (Find(channel) is not { } call || _time.GetElapsedTime(call.StartedAt) < SettleTime) return;
        _encrypted[call.Talkgroup] = _time.GetTimestamp();
        if (!_hasKeys) call.Ended = true;
    }

    private void Close((long, int?) key, Call call)
    {
        call.Ended = true;
        _calls.Remove(key);
        _closed(call);
        // Killing a process tree can take a while, and this is the capture thread.
        Task.Run(call.Pipeline.Dispose);
    }

    public TrunkState GetState(Func<Call, TrunkCallState> describe)
    {
        lock (_lock)
        {
            bool receiving;
            string? wacn, system, nac;
            lock (Parser) (receiving, wacn, system, nac) = (Parser.IsReceiving, Parser.Wacn, Parser.SystemId, Parser.Nac);
            return new TrunkState(receiving, wacn, system, nac, [.. _calls.Values.Select(describe)], _followed, _missed, [.. _outside]);
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var (key, call) in _calls) Close(key, call);
        }
    }
}
