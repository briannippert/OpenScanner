using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using OpenScanner.Server.Audio;
using OpenScanner.Server.Models;
using OpenScanner.Server.Interfaces;

namespace OpenScanner.Server.Services;

/// <summary>
/// Service that manages WebSocket connections and broadcasts real-time updates to clients.
/// </summary>
public class WebSocketBroadcaster
{
    private readonly IRadioSource _radio;
    private readonly ILogger<WebSocketBroadcaster> _logger;
    private readonly ConcurrentDictionary<string, SocketSession> _controlSessions = new();
    private readonly ConcurrentDictionary<string, SocketSession> _audioSessions = new();
    private readonly JsonSerializerOptions _jsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private readonly JsonSerializerOptions _compactOptions;

    /// <summary>Number of connected control (state/log) WebSocket clients.</summary>
    public int ControlClientCount => _controlSessions.Count;

    /// <summary>Number of connected audio-streaming WebSocket clients.</summary>
    public int AudioClientCount => _audioSessions.Count;

    private class SocketSession
    {
        public string Id { get; } = Guid.NewGuid().ToString();
        public WebSocket Socket { get; }
        public SessionOutbox Outbox { get; } = new();

        /// <summary>
        /// Cancelled when the session ends or is dropped. Deliberately never disposed: producers
        /// may still try to cancel it after the session has finished.
        /// </summary>
        public CancellationTokenSource Closed { get; } = new();

        /// <summary>The state updates a control session asked for.</summary>
        public StateUpdates Updates { get; init; }

        /// <summary>What this session negotiated. Control sessions are always <see cref="LiveAudioCodec.LegacyPcm"/>.</summary>
        public LiveAudioCodec Codec { get; }

        /// <summary>
        /// The format most recently announced to this session, so a client joining mid-stream and a
        /// client present across a mono/stereo switch are both told before the samples arrive.
        /// </summary>
        public (int Channels, int SampleRate)? AnnouncedFormat { get; set; }

        /// <summary>The stream <see cref="AnnouncedFormat"/> was announced for.</summary>
        public SoloChannel? AnnouncedSolo { get; set; }

        /// <summary>
        /// The only channel this session hears, or null for the full mix. The choice belongs to the
        /// client: it lasts as long as the connection and no other session is affected.
        /// </summary>
        public SoloChannel? Solo { get; set; }

        /// <summary>Held while switching <see cref="Solo"/> and while queueing audio.</summary>
        public object AudioLock { get; } = new();

        public SocketSession(WebSocket socket, LiveAudioCodec codec = LiveAudioCodec.LegacyPcm)
        {
            Socket = socket;
            Codec = codec;
        }
    }

    /// <summary>Bitrate for mono Opus streams (the single-channel scan path).</summary>
    private const int OpusMonoBitrate = 24000;

    /// <summary>Bitrate for stereo Opus streams (parallel FastScan). The two panned talkers are
    /// distinct sources, so joint-stereo coding saves less than it would on real stereo.</summary>
    private const int OpusStereoBitrate = 40000;

    /// <summary>
    /// A gap this long means a transmission ended. The encoder is reset so it doesn't carry
    /// prediction state — or a stranded partial frame — from one transmission into the next.
    /// </summary>
    private static readonly TimeSpan EncoderGapReset = TimeSpan.FromMilliseconds(200);

    /// <summary>An Opus stream: encoded once, with the same bytes sent to every session that hears it.</summary>
    private sealed class LiveStream
    {
        public OpusStreamEncoder? Encoder;
        public DateTime LastAudioAt = DateTime.MinValue;
    }

    /// <summary>
    /// The full mix, and one stream per soloed channel. Guarded by <see cref="_encoderLock"/>
    /// because <see cref="OpusStreamEncoder"/> is not thread-safe and audio arrives from several
    /// producer threads (the mixer's and the radio's).
    /// </summary>
    private readonly LiveStream _mixStream = new();
    private readonly Dictionary<SoloChannel, LiveStream> _soloStreams = new();
    private HashSet<SoloChannel> _soloed = [];
    private readonly object _encoderLock = new();

    /// <summary>Raised with the channels that at least one client has soloed, when that changes.</summary>
    public event Action<IReadOnlyCollection<SoloChannel>>? SoloedChannelsChanged;

    /// <summary>Number of soloed channels currently being encoded. For tests.</summary>
    internal int SoloEncoderCount { get { lock (_encoderLock) return _soloStreams.Count; } }

    /// <summary>Whether the server can encode Opus. False disables negotiation of it.</summary>
    public bool OpusAvailable { get; private set; } = true;

    /// <summary>How long one send may take before the client is considered stalled and dropped.</summary>
    internal TimeSpan SendTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Initializes a new instance of the <see cref="WebSocketBroadcaster"/> class.
    /// </summary>
    /// <param name="radio">The radio source interface.</param>
    /// <param name="logger">The logger instance.</param>
    public WebSocketBroadcaster(IRadioSource radio, ILogger<WebSocketBroadcaster> logger)
    {
        _radio = radio;
        _logger = logger;
        _compactOptions = CompactState.Options(_jsonOptions);
        _radio.OnStateChanged += BroadcastState;
        _radio.OnNewLog += BroadcastLog;
        _radio.OnNewEvent += BroadcastEvent;
        _radio.OnAudio += chunk => BroadcastAudio(chunk, null);
        _radio.OnChannelAudio += (channel, chunk) => BroadcastAudio(chunk, channel);
    }

    /// <summary>
    /// Handles a new WebSocket connection for control messages (state updates, logs).
    /// </summary>
    /// <param name="socket">The WebSocket connection.</param>
    /// <param name="updates">Which state updates to send.</param>
    public async Task HandleControlConnection(WebSocket socket, StateUpdates updates = StateUpdates.Full)
    {
        var session = new SocketSession(socket) { Updates = updates };

        // Queued before registering, so the initial state is the first thing the client receives.
        if (updates != StateUpdates.None)
            session.Outbox.TryEnqueue(StateMessage(_radio.GetState(), updates));

        _controlSessions.TryAdd(session.Id, session);
        _logger.LogInformation($"New Control WebSocket connection: {session.Id}");

        var sender = RunSender(session, _controlSessions);
        await HandleSessionLoop(session, _controlSessions, sender);
    }

    /// <summary>
    /// Handles a new WebSocket connection for streaming audio data.
    /// </summary>
    /// <param name="socket">The WebSocket connection.</param>
    /// <param name="codec">The codec negotiated from the <c>?codec=</c> query parameter.</param>
    /// <param name="solo">The only channel to send, or null for the full mix. The client can change
    /// it later with a <c>SOLO</c> message.</param>
    public async Task HandleAudioConnection(
        WebSocket socket, LiveAudioCodec codec = LiveAudioCodec.LegacyPcm, SoloChannel? solo = null)
    {
        var session = new SocketSession(socket, codec) { Solo = solo };
        _logger.LogInformation("New Audio WebSocket connection: {Id} ({Codec})", session.Id, codec);

        // The pre-roll only ever holds mono: it is fed by the single-channel decoder path and
        // cleared when decoding starts, so the parallel mixer never contributes to it.
        // It doesn't say which channel it is from, so a soloed session goes without.
        var preRollData = solo == null ? _radio.GetPreRollBuffer() : [];

        // The pre-roll is sent directly, before the sender starts draining live audio.
        List<(byte[] Data, WebSocketMessageType Type)> preRoll;
        if (codec == LiveAudioCodec.LegacyPcm)
        {
            // Registered first, so live audio queues up behind the replay instead of being missed.
            _audioSessions.TryAdd(session.Id, session);
            preRoll = preRollData.Select(chunk => (chunk, WebSocketMessageType.Binary)).ToList();
        }
        else
        {
            // Negotiated clients are registered only after the pre-roll has been flushed, so the
            // replay is contiguous — two interleaved Opus streams would be audibly broken.
            session.AnnouncedFormat = (1, 48000);
            preRoll = BuildPreRollFrames(session, preRollData, session.Id);
            preRoll.Insert(0, (FormatMessageBytes(codec, channels: 1, sampleRate: 48000), WebSocketMessageType.Text));
        }

        try
        {
            await SendFramesAsync(session, preRoll);
        }
        catch (Exception ex)
        {
            DropSession(session, _audioSessions, ex);
        }

        if (!session.Closed.IsCancellationRequested) _audioSessions.TryAdd(session.Id, session);
        RefreshSoloedChannels();

        var sender = RunSender(session, _audioSessions);
        await HandleSessionLoop(session, _audioSessions, sender, text =>
        {
            if (SoloChannel.TryReadMessage(text, out var channel)) SetSolo(session, channel);
        });
        RefreshSoloedChannels();
    }

    /// <summary>
    /// Renders the pre-roll into frames for a negotiated session. Opus sessions get the buffer
    /// re-encoded by a throwaway encoder — the seam where it hands off to the shared live encoder
    /// looks like a single lost packet to the decoder, which costs at most one 20 ms frame of
    /// smearing.
    /// </summary>
    private List<(byte[] Data, WebSocketMessageType Type)> BuildPreRollFrames(
        SocketSession session, byte[][] preRollData, string id)
    {
        var frames = new List<(byte[], WebSocketMessageType)>();
        if (preRollData.Length == 0) return frames;

        if (session.Codec != LiveAudioCodec.Opus)
        {
            foreach (var chunk in preRollData) frames.Add((chunk, WebSocketMessageType.Binary));
            return frames;
        }

        try
        {
            using var encoder = new OpusStreamEncoder(channels: 1, bitrate: OpusMonoBitrate);
            foreach (var chunk in preRollData)
            {
                foreach (var packet in encoder.Push(chunk)) frames.Add((packet, WebSocketMessageType.Binary));
            }
            var tail = encoder.FlushWithSilence();
            if (tail != null) frames.Add((tail, WebSocketMessageType.Binary));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to encode pre-roll for WebSocket {Id}; skipping it", id);
            frames.Clear();
        }

        return frames;
    }

    private async Task HandleSessionLoop(
        SocketSession session, ConcurrentDictionary<string, SocketSession> sessions, Task sender,
        Action<ReadOnlyMemory<byte>>? onText = null)
    {
        var socket = session.Socket;
        var token = session.Closed.Token;
        var buffer = new byte[1024 * 4];
        bool continued = false; // the previous frame was part of the same message
        try
        {
            while (socket.State == WebSocketState.Open)
            {
                var result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), token).WaitAsync(token);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Closed by client", token)
                        .WaitAsync(SendTimeout, token);
                }
                else if (result.MessageType == WebSocketMessageType.Text && result.EndOfMessage && !continued)
                {
                    // Every message we understand fits in one buffer; longer ones are ignored.
                    onText?.Invoke(buffer.AsMemory(0, result.Count));
                }
                continued = !result.EndOfMessage;
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "WebSocket session loop error for {Id}", session.Id);
        }
        finally
        {
            sessions.TryRemove(session.Id, out _);
            session.Closed.Cancel();
            session.Outbox.Clear();
            await sender;
            _logger.LogInformation($"WebSocket disconnected: {session.Id}");
        }
    }

    /// <summary>
    /// Drains one session's outbox. This is the only code that sends once a session is under way,
    /// so a slow client delays nobody but itself and holds no more than its outbox allows.
    /// </summary>
    private async Task RunSender(SocketSession session, ConcurrentDictionary<string, SocketSession> sessions)
    {
        // Let the caller get on with reading from the socket even if there is a backlog already.
        await Task.Yield();
        try
        {
            while (!session.Closed.IsCancellationRequested)
            {
                var message = await session.Outbox.DequeueAsync(session.Closed.Token);

                if (message.Format is { } format &&
                    session.Codec != LiveAudioCodec.LegacyPcm &&
                    (session.AnnouncedFormat != format || session.AnnouncedSolo != message.Solo))
                {
                    // Also announced when only the solo changed: a new stream starts here, and the
                    // client must not carry decoder state over from the old one.
                    var announcement = FormatMessageBytes(session.Codec, format.Channels, format.SampleRate);
                    await SendFramesAsync(session, new[] { (announcement, WebSocketMessageType.Text) });
                    session.AnnouncedFormat = format;
                    session.AnnouncedSolo = message.Solo;
                }

                await SendFramesAsync(session, message.Frames);
            }
        }
        catch (OperationCanceledException) when (session.Closed.IsCancellationRequested)
        {
            // The session ended normally or was dropped elsewhere.
        }
        catch (Exception ex)
        {
            DropSession(session, sessions, ex);
        }
    }

    /// <summary>Sends frames in order, giving each at most <see cref="SendTimeout"/>.</summary>
    private async Task SendFramesAsync(
        SocketSession session, IReadOnlyList<(byte[] Data, WebSocketMessageType Type)> frames)
    {
        foreach (var (data, type) in frames)
        {
            if (session.Socket.State != WebSocketState.Open) return;

            var send = session.Socket.SendAsync(new ArraySegment<byte>(data), type, true, CancellationToken.None);
            try
            {
                // WaitAsync rather than a token on SendAsync: this returns on time even if the
                // underlying write never notices the cancellation.
                await send.WaitAsync(SendTimeout, session.Closed.Token);
            }
            catch
            {
                // An abandoned send faults once the socket is aborted; observe that.
                _ = send.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                throw;
            }
        }
    }

    /// <summary>
    /// Disconnects a client that cannot be sent to and releases what was queued for it. The web
    /// client reconnects by itself, and so starts again from current data.
    /// </summary>
    private void DropSession(
        SocketSession session, ConcurrentDictionary<string, SocketSession> sessions, Exception? cause = null)
    {
        lock (session)
        {
            if (session.Closed.IsCancellationRequested) return;
            sessions.TryRemove(session.Id, out _);
            session.Closed.Cancel();
        }

        session.Outbox.Clear();
        if (cause is null or TimeoutException)
            _logger.LogWarning("Dropping WebSocket {Id}: the client stopped keeping up", session.Id);
        else
            _logger.LogDebug(cause, "Dropping WebSocket {Id} after a failed send", session.Id);
        session.Socket.Abort();
    }

    private OutboundMessage StateMessage(ScannerState state, StateUpdates updates) =>
        TextMessage(OutboundKind.State, new { type = "STATE_UPDATE", payload = ForClients(state) },
            updates == StateUpdates.Compact ? _compactOptions : _jsonOptions);

    private OutboundMessage TextMessage(OutboundKind kind, object data, JsonSerializerOptions? options = null)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(data, options ?? _jsonOptions);
        return new OutboundMessage(kind, new[] { (bytes, WebSocketMessageType.Text) });
    }

    private DateTime _lastStateBroadcast = DateTime.MinValue;
    private ScannerState? _lastSentState;
    private ScannerState? _pendingState;
    private bool _flushScheduled;
    private readonly object _stateLock = new();
    private const int StateIntervalMs = 100;

    /// <summary>
    /// Sends state updates at most every <see cref="StateIntervalMs"/> ms. Updates that arrive
    /// inside the window are coalesced: the newest one is held and sent when the window ends,
    /// so the final state of a burst (e.g. "activity ended") is never dropped.
    /// </summary>
    private void BroadcastState(ScannerState state)
    {
        ScannerState? toSend = null;
        lock (_stateLock)
        {
            var now = DateTime.UtcNow;
            bool criticalUpdate = _lastSentState == null ||
                                  _lastSentState.Status != state.Status ||
                                  _lastSentState.IsHardwareConnected != state.IsHardwareConnected;
            double sinceLast = (now - _lastStateBroadcast).TotalMilliseconds;

            if (criticalUpdate || sinceLast >= StateIntervalMs)
            {
                _lastStateBroadcast = now;
                _lastSentState = state;
                _pendingState = null;
                toSend = state;
            }
            else
            {
                _pendingState = state;
                if (!_flushScheduled)
                {
                    _flushScheduled = true;
                    Task.Delay(StateIntervalMs - (int)sinceLast + 1).ContinueWith(_ => FlushPendingState());
                }
            }
        }

        if (toSend != null) SendLatestState();
    }

    /// <summary>
    /// The spectrum is more than half of a state update, sent up to ten times a second, and only the
    /// RF debug view draws it. That view puts a radio in DEBUG; <c>GET /api/scanner</c> always has it.
    /// </summary>
    private static ScannerState ForClients(ScannerState state) =>
        state is null or { Status: "DEBUG" } ? state! : state with { RfSpectrum = null };

    private readonly object _stateSendLock = new();

    /// <summary>
    /// Sends the newest chosen state. The choice is made under <see cref="_stateLock"/> but the
    /// send happens after it; two threads could send in the opposite order and leave clients on
    /// the older state (RECEIVING after IDLE), since each outbox keeps only its newest state.
    /// Sends are serialized and each carries the newest state, so the last one is never stale.
    /// </summary>
    private void SendLatestState()
    {
        lock (_stateSendLock)
        {
            ScannerState? latest;
            lock (_stateLock) latest = _lastSentState;
            if (latest == null) return;

            // Written at most once in each form, and only in the forms someone is listening for.
            OutboundMessage? full = null, compact = null;
            foreach (var session in _controlSessions.Values)
            {
                if (session.Updates == StateUpdates.None) continue;
                var message = session.Updates == StateUpdates.Compact
                    ? compact ??= StateMessage(latest, StateUpdates.Compact)
                    : full ??= StateMessage(latest, StateUpdates.Full);
                if (!session.Outbox.TryEnqueue(message)) DropSession(session, _controlSessions);
            }
        }
    }

    private void FlushPendingState()
    {
        ScannerState? toSend;
        lock (_stateLock)
        {
            _flushScheduled = false;
            toSend = _pendingState;
            _pendingState = null;
            if (toSend == null) return;
            _lastStateBroadcast = DateTime.UtcNow;
            _lastSentState = toSend;
        }
        SendLatestState();
    }

    /// <summary>
    /// Sends a log entry to control clients as <c>NEW_LOG</c>. Clients upsert by id, so this
    /// also updates an entry already shown (e.g. when its AI analysis arrives).
    /// </summary>
    public void BroadcastLog(CallLog log)
    {
        var msg = new { type = "NEW_LOG", payload = log };
        BroadcastJson(msg);
    }

    /// <summary>
    /// Sends an incident's new AI summary to control clients as <c>INCIDENT_SUMMARY</c>, so an
    /// open map shows it without reloading.
    /// </summary>
    public void BroadcastIncidentSummary(IncidentSummary summary)
    {
        BroadcastJson(new { type = "INCIDENT_SUMMARY", payload = summary });
    }

    public void BroadcastMutes() => BroadcastJson(new { type = "MUTES_CHANGED" });

    private void BroadcastEvent(RadioEvent e)
    {
        var msg = new { type = "NEW_EVENT", payload = e };
        BroadcastJson(msg);
    }

    /// <summary>
    /// Broadcasts a self-update progress line to control clients as
    /// <c>{ type: "UPDATE_PROGRESS", payload: { phase, line, state } }</c>.
    /// </summary>
    public void BroadcastUpdateProgress(string phase, string line, string state)
    {
        var msg = new { type = "UPDATE_PROGRESS", payload = new { phase, line, state } };
        BroadcastJson(msg);
    }

    /// <summary>Sends a chunk to the sessions listening to <paramref name="solo"/>, or to the full mix when null.</summary>
    private void BroadcastAudio(AudioChunk chunk, SoloChannel? solo)
    {
        if (_audioSessions.IsEmpty)
        {
            // Nobody is listening, so don't spend CPU encoding. The encoder is reset lazily on the
            // next chunk via the gap check below.
            return;
        }

        // Log occasionally to confirm flow. Debug: at Information this was several lines every
        // five seconds for as long as anything was on air.
        if (DateTime.UtcNow.Second % 5 == 0 && DateTime.UtcNow.Millisecond < 20)
        {
            _logger.LogDebug("[WebSocket] Sending {Bytes} bytes to {Clients} clients", chunk.Pcm.Length, _audioSessions.Count);
        }

        var packets = EncodeForOpusSessions(chunk, solo);

        foreach (var session in _audioSessions.Values)
        {
            lock (session.AudioLock)
            {
                if (session.Solo == solo) QueueAudioChunk(session, chunk, packets, solo);
            }
        }
    }

    /// <summary>
    /// Encodes a chunk once for every Opus session listening to <paramref name="solo"/> (null for
    /// the full mix), or returns null when there is none.
    /// </summary>
    private IReadOnlyList<byte[]>? EncodeForOpusSessions(AudioChunk chunk, SoloChannel? solo)
    {
        lock (_encoderLock)
        {
            // Checked under the lock, so an encoder can't be created just after
            // RefreshSoloedChannels has cleaned up behind its last listener.
            bool anyOpus = false;
            foreach (var session in _audioSessions.Values)
            {
                if (session.Codec == LiveAudioCodec.Opus && session.Solo == solo) { anyOpus = true; break; }
            }
            if (!anyOpus) return null;

            LiveStream? stream = _mixStream;
            if (solo != null && !_soloStreams.TryGetValue(solo, out stream))
                _soloStreams[solo] = stream = new LiveStream();

            try
            {
                var now = DateTime.UtcNow;
                bool gap = now - stream.LastAudioAt > EncoderGapReset;
                stream.LastAudioAt = now;

                if (stream.Encoder == null || stream.Encoder.Channels != chunk.Channels)
                {
                    stream.Encoder?.Dispose();
                    stream.Encoder = new OpusStreamEncoder(
                        chunk.Channels,
                        chunk.Channels == 1 ? OpusMonoBitrate : OpusStereoBitrate);
                }
                else if (gap)
                {
                    stream.Encoder.Reset();
                }

                return stream.Encoder.Push(chunk.Pcm);
            }
            catch (Exception ex)
            {
                // Never let an encoder fault take down live audio; drop to PCM for everyone.
                _logger.LogError(ex, "Opus encoding failed; disabling Opus for new connections");
                stream.Encoder?.Dispose();
                stream.Encoder = null;
                OpusAvailable = false;
                return null;
            }
        }
    }

    /// <summary>Switches one audio session to a soloed channel, or back to the full mix with null.</summary>
    private void SetSolo(SocketSession session, SoloChannel? solo)
    {
        // Under the same lock as queueing, so nothing from the old stream is queued after this.
        lock (session.AudioLock)
        {
            if (session.Solo == solo) return;
            session.Solo = solo;
            session.Outbox.ClearAudio();
        }
        RefreshSoloedChannels();
    }

    /// <summary>
    /// Releases the encoders of channels nobody solos any more and reports which are still soloed.
    /// </summary>
    private void RefreshSoloedChannels()
    {
        // Reported under the lock so that concurrent changes can't arrive out of order.
        lock (_encoderLock)
        {
            var soloed = _audioSessions.Values.Select(s => s.Solo).OfType<SoloChannel>().ToHashSet();
            foreach (var gone in _soloStreams.Keys.Where(c => !soloed.Contains(c)).ToList())
            {
                _soloStreams[gone].Encoder?.Dispose();
                _soloStreams.Remove(gone);
            }
            if (soloed.SetEquals(_soloed)) return;
            _soloed = soloed;
            SoloedChannelsChanged?.Invoke(soloed);
        }
    }

    /// <summary>
    /// Queues one chunk's worth of frames for a session as a single message, so it is sent or
    /// dropped as a whole.
    /// </summary>
    private static void QueueAudioChunk(
        SocketSession session, AudioChunk chunk, IReadOnlyList<byte[]>? packets, SoloChannel? solo)
    {
        List<(byte[], WebSocketMessageType)> frames = new();

        if (session.Codec == LiveAudioCodec.Opus)
        {
            if (packets != null)
            {
                foreach (var packet in packets) frames.Add((packet, WebSocketMessageType.Binary));
            }
        }
        else
        {
            frames.Add((chunk.Pcm, WebSocketMessageType.Binary));
        }

        // Queued even with no frames yet: the format announcement may still be due.
        session.Outbox.TryEnqueue(
            new OutboundMessage(OutboundKind.Audio, frames, (chunk.Channels, chunk.SampleRate), solo));
    }

    private void BroadcastJson(object data)
    {
        if (_controlSessions.IsEmpty) return;

        var message = TextMessage(OutboundKind.Reliable, data);
        foreach (var session in _controlSessions.Values)
        {
            if (!session.Outbox.TryEnqueue(message)) DropSession(session, _controlSessions);
        }
    }

    /// <summary>
    /// Builds the <c>AUDIO_FORMAT</c> text frame. Unlike the control socket's state updates, this
    /// travels on the audio socket itself, so it is strictly ordered against the samples it
    /// describes — which is what makes the channel count trustworthy across a scan-mode switch.
    /// </summary>
    private byte[] FormatMessageBytes(LiveAudioCodec codec, int channels, int sampleRate)
    {
        var payload = codec == LiveAudioCodec.Opus
            ? (object)new
            {
                codec = "opus",
                sampleRate,
                channels,
                frameMs = 20,
                bitrate = channels == 1 ? OpusMonoBitrate : OpusStereoBitrate,
            }
            : new { codec = "pcm_s16le", sampleRate, channels };

        var json = JsonSerializer.Serialize(new { type = "AUDIO_FORMAT", payload }, _jsonOptions);
        return Encoding.UTF8.GetBytes(json);
    }
}
