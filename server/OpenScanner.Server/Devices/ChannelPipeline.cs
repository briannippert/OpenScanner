using OpenScanner.Server.Decoders;
using OpenScanner.Server.DSP;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;
using OpenScanner.Server.Services;

namespace OpenScanner.Server.Devices;

/// <summary>
/// Manages one always-on decoder pipeline for a single channel during parallel FastScan.
/// Owns a Channelizer that isolates the channel from wideband IQ, and either feeds a
/// decoder process (for digital modes like P25/DMR) or uses the FM audio directly
/// (for analog modes like NFM/AM).
/// </summary>
public class ChannelPipeline : IDisposable
{
    internal ChannelDiagnostics Diagnostics { get; }
    private readonly Channel _channel;
    private readonly Channelizer _channelizer;
    private readonly IDecoderFactory? _decoderFactory;
    private readonly ILogger _logger;
    private readonly ILoggerFactory _loggerFactory;
    private readonly double _squelchDb;

    private IDecoder? _decoder;
    private CancellationTokenSource? _decoderCts;
    private bool _decoderStarted;
    private bool _disposed;

    // Per-channel MDC1200 decoder for analog modes. Each parallel channel needs its
    // own decoder so bursts are attributed to the right channel (a single shared
    // decoder fed interleaved audio can neither decode reliably nor attribute).
    private Mdc1200Decoder? _mdc;

    // Voice filter for analog modes (de-emphasis, CTCSS high-pass, voice-band low-pass).
    private readonly AnalogAudioFilter? _audioFilter;

    // Pre-allocated output buffer for channelizer (avoids per-call allocation)
    private byte[] _audioBuffer;
    // Bytes in _audioBuffer produced by ChannelizeIQ and not yet dispatched.
    private int _pendingAudioBytes;

    // Activity state
    // Written from the SDR read loop (squelch, digital hang check) and, for digital channels,
    // from the decoder's reader threads. _activityLock makes "is the hang over?" and "voice
    // just arrived" atomic with respect to each other, so a call can't be ended under a decoder
    // that has just refreshed it.
    private readonly object _activityLock = new();
    private volatile bool _isActive;
    private readonly bool _p25;
    private (int? Source, int? Target, DateTime When) _pendingIds;
    private DateTime _lastActivityTime = DateTime.MinValue;

    // Analog squelch: per-5 ms decisions on in-channel power and FM noise quieting, with a
    // frozen-while-open noise floor, hysteresis and a delay line that mutes the noise burst at
    // the end of each transmission. See AnalogSquelch. Null for digital channels.
    private readonly AnalogSquelch? _squelch;
    private float[] _powerBuffer;
    private byte[] _filteredBuffer;
    private byte[] _gatedBuffer;
    private DateTime _lastSquelchOpen = DateTime.MinValue;
    private readonly int _outputRate;

    // Digital channels are marked inactive after this long without voice audio.
    private const double DigitalHangSeconds = 2.0;
    // 16-bit PCM peak below which a decoder chunk is treated as inter-call filler.
    private const short DigitalSilencePeak = 1200;

    // Signal level metering (read from channelizer's pre-demod IQ power)

    /// <summary>Fires when decoded audio is available.</summary>
    public event Action<Channel, byte[]>? OnAudio;

    /// <summary>
    /// Fires with audio heard only because the squelch is held open by monitor: noise or a
    /// signal too weak to open it. For live listening only — not recorded, not analysed.
    /// </summary>
    public event Action<Channel, byte[]>? OnMonitorAudio;

    /// <summary>Fires when voice/digital activity is detected on this channel.</summary>
    public event Action<Channel, int?, int?, string?>? OnActivity;

    /// <summary>Fires when activity stops (silence timeout).</summary>
    public event Action<Channel>? OnActivityEnded;

    /// <summary>Fires for decoder metadata lines (logging/debug).</summary>
    public event Action<Channel, string>? OnMetadata;

    /// <summary>Fires while an encrypted call the channel has no key for is on the air, with a description of it.</summary>
    public event Action<Channel, string>? OnEncrypted;

    /// <summary>Whether this channel currently has active audio/voice.</summary>
    public bool IsActive => _isActive;

    /// <summary>Latest measured signal level in dB (in-channel power before demod, updated every ~100ms).</summary>
    public double SignalLevelDb => _channelizer.SignalPowerDb;
    internal double? MeasuredPowerDb => _channelizer.MeasuredPowerDb;

    /// <summary>
    /// Measured frequency error of the received carrier, in Hz. Over a transmitter known to be
    /// on-frequency this is the dongle's crystal error, which is what makes ppm calibratable
    /// from the UI instead of guessed. Null until a signal has been present.
    /// </summary>
    public double? MeasuredOffsetHz => _isActive ? _channelizer.FrequencyOffsetHz : null;

    /// <summary>
    /// Squelch threshold for analog channels, in dB of SNR above the noise floor. Takes effect
    /// on the next block, so changing squelch mid-scan works without rebuilding the pipeline.
    /// </summary>
    public double SquelchDb
    {
        get => _squelch?.ThresholdDb ?? _squelchDb;
        set { if (_squelch != null) _squelch.ThresholdDb = value; }
    }

    /// <summary>
    /// Until when the squelch is held open (monitor). Analog only; digital audio already
    /// passes unsquelched. Set to the past to end monitoring early.
    /// </summary>
    public DateTime MonitorUntil { get; set; } = DateTime.MinValue;

    private double SquelchDelayMs(AnalogSquelch squelch) => squelch.DelaySamples * 1000.0 / _outputRate;

    /// <summary>Whether the analog squelch is open on a carrier right now (monitor aside).</summary>
    public bool IsSquelchOpen => _squelch?.IsOpen ?? false;

    /// <summary>Whether monitoring is in effect right now.</summary>
    public bool IsMonitoring => _squelch != null && DateTime.UtcNow < MonitorUntil;

    /// <summary>The channel this pipeline is assigned to.</summary>
    public Channel Channel => _channel;

    /// <summary>
    /// Creates a channel pipeline for parallel FastScan decoding.
    /// </summary>
    /// <param name="channel">The radio channel to decode</param>
    /// <param name="inputSampleRate">RTL-SDR sample rate in Hz</param>
    /// <param name="outputSampleRate">Audio output rate (typically 48000)</param>
    /// <param name="centerFreqMhz">SDR center frequency in MHz</param>
    /// <param name="decoderFactory">Factory for creating decoders; may be null for analog channels</param>
    /// <param name="logger">Logger instance</param>
    /// <param name="loggerFactory">Factory for per-channel sub-loggers (MDC1200 decoder)</param>
    /// <param name="squelchDb">Squelch threshold, in dB of SNR above the noise floor (analog modes)</param>
    public ChannelPipeline(
        Channel channel,
        int inputSampleRate,
        int outputSampleRate,
        double centerFreqMhz,
        IDecoderFactory? decoderFactory,
        ILogger logger,
        ILoggerFactory loggerFactory,
        double squelchDb = -55.0)
    {
        _channel = channel;
        _p25 = string.Equals(channel.Mode, "P25", StringComparison.OrdinalIgnoreCase);
        _decoderFactory = decoderFactory;
        _logger = logger;
        _loggerFactory = loggerFactory;
        _squelchDb = squelchDb;

        // Frequency offset from SDR center (in Hz)
        double offsetHz = (channel.Frequency - centerFreqMhz) * 1e6;

        bool isAm = channel.Mode?.ToUpper() == "AM";
        var (channelCutoffHz, deviationHz) = FilterProfile(
            // Phase 2 needs the full channel: the narrow P25 filter would cut into its faster symbols.
            channel.Mode, channel.IsP25Phase2 ? null : channel.Bandwidth);
        _outputRate = outputSampleRate;
        _audioFilter = CreateAudioFilter(channel.Mode, outputSampleRate);
        if (!NeedsDecoderProcess(channel.Mode))
        {
            string? m = channel.Mode?.ToUpperInvariant();
            bool quieting = m is "NFM" or "FM";
            _squelch = new AnalogSquelch(
                outputSampleRate, squelchDb, useNoiseQuieting: quieting,
                noiseReferenceDb: quieting
                    ? NoiseReferenceDb(channelCutoffHz, deviationHz, outputSampleRate) - NoiseReferenceMarginDb
                    : null,
                ctcssHz: quieting ? channel.CtcssHz : null);
        }
        _channelizer = new Channelizer(
            inputSampleRate, outputSampleRate, offsetHz, isAm, channelCutoffHz, deviationHz,
            _p25 ? channel.P25Demodulation : null,
            channel.IsP25Phase2 ? P25Simulcast.Phase2SymbolRate : P25Simulcast.Phase1SymbolRate);

        Diagnostics = new ChannelDiagnostics(_p25, _channelizer.Simulcast?.Selector, channel.IsP25Phase2, channel.P25Trunking);

        // Pre-allocate audio buffers (generous size for typical IQ chunk of 65536 bytes)
        _audioBuffer = new byte[_channelizer.MaxOutputBytes(65536 * 2)];
        _powerBuffer = new float[_audioBuffer.Length / 2];
        _filteredBuffer = new byte[_audioBuffer.Length];
        _gatedBuffer = new byte[_audioBuffer.Length];
    }

    /// <summary>
    /// Start the decoder process (for digital modes) or prepare for direct audio (analog modes).
    /// </summary>
    public void Start(CancellationToken token)
    {
        if (_decoderStarted) return;
        _decoderStarted = true;

        _decoderCts = CancellationTokenSource.CreateLinkedTokenSource(token);

        bool needsDecoder = NeedsDecoderProcess(_channel.Mode);

        if (needsDecoder)
        {
            StartDecoderProcess(_decoderCts.Token);
        }
        else
        {
            // Analog channel: decode MDC1200 unit IDs from the demodulated FM audio and
            // surface them as this channel's source ID via the normal activity path.
            _mdc = new Mdc1200Decoder(_loggerFactory.CreateLogger<Mdc1200Decoder>());
            _mdc.OnPacket += pkt =>
                OnActivity?.Invoke(_channel, pkt.UnitId, null, pkt.IsEmergency ? "EMRG" : null);
        }

        _logger.LogInformation(
            $"ChannelPipeline started: {_channel.AlphaTag} ({_channel.Frequency} MHz) " +
            $"[{_channel.Mode}] decoder={needsDecoder}");
    }

    /// <summary>
    /// Process a chunk of wideband IQ data. Channelizes to this channel's frequency,
    /// feeds to the decoder (if digital), and monitors for activity.
    /// Equivalent to <see cref="ChannelizeIQ"/> followed by <see cref="DispatchAudio"/>.
    /// </summary>
    public void ProcessIQ(byte[] iq, int length)
    {
        ChannelizeIQ(iq, length);
        DispatchAudio();
    }

    /// <summary>
    /// Compute phase: channelize a chunk of wideband IQ into this pipeline's audio buffer
    /// without raising any events. Touches only this pipeline's own state, so different
    /// pipelines may run this concurrently over the same (read-only) IQ buffer.
    /// Must be followed by <see cref="DispatchAudio"/> before the next chunk.
    /// </summary>
    public void ChannelizeIQ(byte[] iq, int length)
    {
        _pendingAudioBytes = 0;
        if (_disposed) return;

        // Ensure buffer is large enough
        int maxOut = _channelizer.MaxOutputBytes(length);
        if (_audioBuffer.Length < maxOut)
        {
            _audioBuffer = new byte[maxOut];
            _powerBuffer = new float[maxOut / 2];
            _filteredBuffer = new byte[maxOut];
            _gatedBuffer = new byte[maxOut];
        }

        _pendingAudioBytes = _channelizer.ProcessIQ(
            iq, length, _audioBuffer, _squelch != null ? _powerBuffer : null);
    }

    /// <summary>
    /// Dispatch phase: hand the audio produced by the last <see cref="ChannelizeIQ"/> to the
    /// decoder or squelch/activity logic, raising events. Event handlers share state across
    /// channels, so callers must invoke this sequentially, one pipeline at a time.
    /// </summary>
    public void DispatchAudio()
    {
        int audioBytes = _pendingAudioBytes;
        _pendingAudioBytes = 0;
        if (_disposed || audioBytes <= 0) return;

        Diagnostics.Observe(Environment.TickCount64, _isActive, SignalLevelDb, _channelizer.FrequencyOffsetHz);
        bool needsDecoder = NeedsDecoderProcess(_channel.Mode);

        if (needsDecoder)
        {
            if (_channelizer.Simulcast is { } demod && demod.TryReadQuality(out var blocks, out var error) && _isActive)
            {
                _logger.LogDebug("P25 {Channel}: {Power:F1} dB, {Blocks} CQPSK blocks, RMS phase error {Error:F1} degrees",
                    _channel.AlphaTag, SignalLevelDb, blocks, blocks == 0 ? (double?)null : error);
            }

            // Feed channelized samples to the decoder process stdin
            if (_decoder is { CanFeedInput: true } decoder)
            {
                decoder.FeedInput(_audioBuffer, 0, audioBytes);
            }

            // Digital activity is refreshed by the decoder callbacks (voice audio /
            // OnActivity). dsd-fme keeps emitting audio between calls, so without an
            // idle reset here the channel would read "active" forever. This runs on
            // every IQ chunk, so it fires even when the decoder has gone quiet.
            bool ended = false;
            lock (_activityLock)
            {
                if (_isActive && (DateTime.UtcNow - _lastActivityTime).TotalSeconds > DigitalHangSeconds)
                {
                    _isActive = false;
                    ended = true;
                }
            }
            if (ended) OnActivityEnded?.Invoke(_channel);
        }
        else
        {
            // Analog mode: channelizer output IS the audio, once it has been through the voice
            // filter. Filter every chunk, squelched or not, so the filter state stays continuous.
            // The squelch measures the raw discriminator (it needs the noise the filter removes).
            var squelch = _squelch!;
            squelch.Monitor = DateTime.UtcNow < MonitorUntil;
            Buffer.BlockCopy(_audioBuffer, 0, _filteredBuffer, 0, audioBytes);
            _audioFilter?.Process(_filteredBuffer, audioBytes);
            bool audible = squelch.Process(
                _powerBuffer, _audioBuffer, _filteredBuffer, _gatedBuffer, audioBytes / 2);

            if (squelch.IsOpen)
            {
                _lastSquelchOpen = DateTime.UtcNow;
                if (!_isActive)
                {
                    _isActive = true;
                    OnActivity?.Invoke(_channel, null, null, null);
                }
                _lastActivityTime = DateTime.UtcNow;
            }
            else if (_isActive && (DateTime.UtcNow - _lastActivityTime).TotalSeconds > 2.0)
            {
                _isActive = false;
                OnActivityEnded?.Invoke(_channel);
            }

            // The squelch's output lags its decision by its delay line, so emit whenever the
            // delayed audio is audible rather than when the decision is open: that is what
            // lets the tail of a transmission out while the noise burst after it stays muted.
            if (audible)
            {
                var chunk = new byte[audioBytes];
                Buffer.BlockCopy(_gatedBuffer, 0, chunk, 0, audioBytes);

                // Audio still inside the delay line from an open squelch is a real transmission;
                // anything else got through only because monitor holds the squelch open.
                double sinceOpenMs = (DateTime.UtcNow - _lastSquelchOpen).TotalMilliseconds;
                bool carrier = squelch.IsOpen || sinceOpenMs <= SquelchDelayMs(squelch) + 50;
                if (!carrier)
                {
                    OnMonitorAudio?.Invoke(_channel, chunk);
                    return;
                }

                OnAudio?.Invoke(_channel, chunk);

                // Feed the same carrier audio to this channel's MDC1200 decoder so a
                // PTT/emergency burst is attributed to this channel.
                _mdc?.ProcessAudio(chunk);
            }
        }
    }

    /// <summary>
    /// Stop and clean up the pipeline.
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _decoderCts?.Cancel();
        _decoder?.Stop();
        _decoder = null;
        _mdc = null;
        _decoderCts?.Dispose();
    }

    // --- Private helpers ---

    /// <summary>
    /// True if a 16-bit LE PCM chunk contains audio above the silence floor
    /// (i.e. actual decoded voice, not dsd-fme's inter-call filler).
    /// </summary>
    private static bool HasVoiceSignal(byte[] chunk)
    {
        // Sample sparsely — we only need to know if any sample is loud.
        for (int i = 0; i + 1 < chunk.Length; i += 8)
        {
            short sample = (short)(chunk[i] | (chunk[i + 1] << 8));
            if (sample > DigitalSilencePeak || sample < -DigitalSilencePeak) return true;
        }
        return false;
    }

    /// <summary>
    /// Channel filter cutoff (one-sided, Hz) and the deviation that maps to ~80% of full scale
    /// in the discriminator output, for a mode.
    ///
    /// P25 and DMR default to a 6.25 kHz cutoff. Narrow P25 uses 3 kHz. Their output scale is NOT their
    /// nominal deviation (C4FM 1800 Hz, DMR 4FSK 1944 Hz): scaled that tightly, carrier
    /// frequency error plus filter overshoot drive the outer symbols into clipping and dsd-fme
    /// cannot slice them. Measured on an off-air DMR simplex capture (Nov 2026), decoding was
    /// clean with a scale reference anywhere from 3.5 kHz to 38 kHz, degraded at 2.5 kHz and
    /// failed outright at 1944 Hz — no call LC, no color code, garbled voice. 5 kHz sits in the
    /// clean range and is what FastScan used before the narrow scaling was introduced.
    ///
    /// Analog FM is sized from the channel's <paramref name="bandwidth"/>: a narrowband channel
    /// (2.5 kHz deviation, ~11 kHz Carson bandwidth) gets a 6.5 kHz cutoff, a wideband one
    /// (5 kHz, ~16 kHz) gets 9 kHz. Both leave about 1 kHz of margin for crystal error. The
    /// scale reference is twice the nominal deviation, so over-deviated audio has 6 dB of
    /// headroom in the discriminator instead of clipping there; <see cref="AnalogAudioGain"/>
    /// restores the level after the audio filter. The old 12.5 kHz cutoff for every FM channel
    /// let roughly twice the noise bandwidth and part of the adjacent channel through.
    /// Anything unrecognised gets no channel filter, preserving the pre-2026 behaviour.
    /// </summary>
    internal static (double CutoffHz, double DeviationHz) FilterProfile(string? mode, string? bandwidth = null) =>
        mode?.ToUpperInvariant() switch
        {
            "P25" when bandwidth == Channel.NarrowP25 => (3000, DigitalScaleReferenceHz),
            "P25" or "DMR" => (6250, DigitalScaleReferenceHz),
            "NFM" or "FM" => IsWideband(mode, bandwidth) ? (9000, 2 * 5000) : (6500, 2 * 2500),
            "AM" => (5000, 5000),
            _ => (0, 5000),
        };

    internal static NfmNoiseReducer? CreateNoiseReducer(Channel channel) =>
        channel.Mode?.ToUpperInvariant() is "NFM" or "FM" &&
        !IsWideband(channel.Mode, channel.Bandwidth) ? new() : null;

    /// <summary>
    /// Whether an analog FM channel is 25 kHz wideband. An explicit bandwidth wins; otherwise
    /// NFM means narrow and plain FM means wide.
    /// </summary>
    internal static bool IsWideband(string? mode, string? bandwidth) =>
        bandwidth?.Trim().ToLowerInvariant() switch
        {
            "wide" => true,
            "narrow" => false,
            _ => string.Equals(mode, "FM", StringComparison.OrdinalIgnoreCase),
        };

    /// <summary>
    /// The calibrated reference is lowered by this much. Too low only understates quieting
    /// until the first noise block corrects it; too high would make plain noise look quieted.
    /// </summary>
    private const double NoiseReferenceMarginDb = 2.0;

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(double, double, int), double> NoiseReferenceCache = new();

    /// <summary>
    /// The FM discriminator's HF noise level with no carrier, for a channel profile. An FM
    /// discriminator fed pure noise outputs the noise's phase, whose statistics don't depend on
    /// the noise power — so this is a property of the channel filter and scaling alone, and
    /// can be found by simulating it once rather than by waiting for the channel to go quiet.
    /// </summary>
    internal static double NoiseReferenceDb(double cutoffHz, double deviationHz, int sampleRate) =>
        NoiseReferenceCache.GetOrAdd((cutoffHz, deviationHz, sampleRate), key =>
        {
            // The channel filter runs at the output rate and sets the noise bandwidth, so a
            // channelizer with no decimation reproduces the discriminator's view of noise.
            var ch = new Channelizer(key.Item3, key.Item3, 0, false, key.Item1, key.Item2);
            var rng = new Random(12345);
            var iq = new byte[key.Item3 / 2 * 2]; // 0.5 s of complex samples
            for (int i = 0; i < iq.Length; i += 2)
            {
                double u1 = 1.0 - rng.NextDouble(), u2 = rng.NextDouble();
                double r = 20.0 * Math.Sqrt(-2 * Math.Log(u1));
                iq[i] = (byte)Math.Clamp(Math.Round(127.5 + r * Math.Cos(2 * Math.PI * u2)), 0, 255);
                iq[i + 1] = (byte)Math.Clamp(Math.Round(127.5 + r * Math.Sin(2 * Math.PI * u2)), 0, 255);
            }
            var pcm = new byte[ch.MaxOutputBytes(iq.Length)];
            int n = ch.ProcessIQ(iq, iq.Length, pcm);
            // Skip the filters' start-up transient.
            return AnalogSquelch.DiscriminatorNoiseDb(pcm.AsSpan(0, n), key.Item3, skipSamples: key.Item3 / 20);
        });

    /// <summary>Make-up gain after the analog audio filter; undoes the 2x headroom in <see cref="FilterProfile"/>.</summary>
    internal const double AnalogAudioGain = 2.0;

    /// <summary>
    /// The voice audio filter for an analog mode, or null for modes whose output must stay raw
    /// (digital, which feeds dsd-fme) or that have no voice profile.
    /// </summary>
    internal static AnalogAudioFilter? CreateAudioFilter(string? mode, int sampleRate) =>
        mode?.ToUpperInvariant() switch
        {
            "NFM" or "FM" => new AnalogAudioFilter(sampleRate, AnalogAudioFilter.NfmDeemphasisSeconds, AnalogAudioGain),
            "AM" => new AnalogAudioFilter(sampleRate, deemphasisSeconds: 0),
            _ => null,
        };

    /// <summary>Discriminator scale reference for digital modes; see <see cref="FilterProfile"/>.</summary>
    internal const double DigitalScaleReferenceHz = 5000;

    /// <summary>
    /// Whether this mode requires a decoder process (dsd-fme).
    /// P25 and DMR need digital voice decoding; NFM/AM/WFM are decoded by the channelizer.
    /// </summary>
    private static bool NeedsDecoderProcess(string? mode) => GainClasses.ForMode(mode) == GainClass.Digital;

    private void StartDecoderProcess(CancellationToken token)
    {
        _decoder = (_decoderFactory ?? throw new InvalidOperationException(
            $"A digital channel ({_channel.Mode}) needs a decoder factory")).GetDecoder(_channel.Mode);

        // Set InputSource so the decoder reads from stdin instead of rtl_fm.
        // This enables us to feed channelized audio via FeedInput().
        _decoder.InputSource = DSDBase.StdinSource;

        // A followed call is fed what it has missed before its decoder is up.
        if (_channel.TrunkSystem != null) (_decoder as DSDBase)?.QueueInput();

        _decoder.OnAudio += (chunk) =>
        {
            // A control channel carries no voice. Its calls have pipelines of their own.
            if (_disposed || _channel.P25Trunking) return;

            // Only treat non-silent audio as activity — dsd-fme emits low-level
            // filler between calls, which must not keep the channel "active".
            if (HasVoiceSignal(chunk))
            {
                bool start;
                int? src = null, tgt = null;
                lock (_activityLock)
                {
                    var now = DateTime.UtcNow;
                    start = _p25 && !_isActive;
                    if (start && (now - _pendingIds.When).TotalSeconds < 1)
                        (src, tgt) = (_pendingIds.Source, _pendingIds.Target);
                    _pendingIds = default;
                    _isActive = true;
                    _lastActivityTime = now;
                }
                // Start recording before handing off the first audible chunk, even
                // when we joined mid-call and have no usable link control yet.
                if (start) OnActivity?.Invoke(_channel, src, tgt, null);
            }

            OnAudio?.Invoke(_channel, chunk);
        };

        _decoder.OnActivity += (src, tgt, tone) =>
        {
            if (_disposed || _channel.P25Trunking) return;

            lock (_activityLock)
            {
                // DSD-FME announces LDU sync before checking FEC. Failed frames
                // can produce no audio at all. Keep IDs until voice confirms a
                // call, but never delay an emergency or extend a call on sync.
                if (_p25 && tone == null)
                {
                    if (src == null && tgt == null) return;
                    if (!_isActive)
                    {
                        _pendingIds = (src, tgt, DateTime.UtcNow);
                        return;
                    }
                }
                else
                {
                    _isActive = true;
                    _lastActivityTime = DateTime.UtcNow;
                }
            }
            OnActivity?.Invoke(_channel, src, tgt, tone);
        };

        _decoder.OnMetadata += (line) =>
        {
            Diagnostics.Metadata(line);
            OnMetadata?.Invoke(_channel, line);
        };

        _decoder.OnEncrypted += (label) =>
        {
            if (!_disposed && !_channel.P25Trunking) OnEncrypted?.Invoke(_channel, label);
        };

        // Start the decoder process asynchronously. The decoder is captured: Dispose() clears
        // the field, possibly before this task runs.
        var decoder = _decoder;
        Task.Run(() => DecoderRunner.RunAsync(decoder, _channel, _logger, token), token);
    }

}
