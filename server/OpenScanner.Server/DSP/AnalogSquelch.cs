namespace OpenScanner.Server.DSP;

/// <summary>
/// Carrier squelch for one analog channel, run on the 48 kHz output stream in 5 ms blocks.
///
/// <para><b>Two tests, both needed to open.</b>
/// <list type="bullet">
/// <item><b>Power SNR:</b> in-channel power (post channel filter, pre-demod) above a noise floor.</item>
/// <item><b>Noise quieting:</b> energy of the raw discriminator output above 4 kHz, compared
/// with its level when no carrier is present. Voice transmitters cut audio off at 3 kHz, so
/// everything up there is FM noise. A real carrier "quiets" it, while broadband interference
/// (ignition noise, desense, a rising noise floor) raises in-channel power without quieting
/// anything. Power alone opened on that interference and recorded static.</item>
/// </list></para>
///
/// <para><b>Noise floor.</b> Minimum statistics: it falls quickly toward quieter blocks and
/// rises at only <see cref="FloorRiseDbPerSecond"/>, and it is frozen while the squelch is open.
/// The previous estimator kept adapting during a transmission, so a long one dragged the floor
/// up into itself and squelched itself off mid-sentence.</para>
///
/// <para><b>Hysteresis and hang.</b> Opens at the threshold, closes 3 dB lower, and only after
/// the close condition has held for <see cref="CloseHangMs"/>. That rides through brief fades
/// on mobiles without chopping.</para>
///
/// <para><b>Tail elimination.</b> Audio passes through a delay line slightly longer than the
/// hang. When a close is confirmed, the samples since the close condition began are still in
/// the line, so the burst of discriminator noise at the end of every transmission is muted
/// after the fact rather than heard. Gain changes are ramped, so opening and closing don't click.</para>
/// </summary>
public sealed class AnalogSquelch
{
    /// <summary>Decision block length.</summary>
    public const int BlockMs = 5;

    /// <summary>How long the close condition must hold before the squelch closes.</summary>
    public const int CloseHangMs = 100;

    /// <summary>Hysteresis: the squelch closes this far below the open threshold.</summary>
    public const double HysteresisDb = 3.0;

    /// <summary>How fast the noise floor may rise while the channel is quiet.</summary>
    public const double FloorRiseDbPerSecond = 0.5;

    /// <summary>Discriminator noise must drop at least this far below its no-carrier level to open.</summary>
    public const double OpenQuietingDb = 4.0;

    /// <summary>Below this much quieting an open squelch treats the carrier as gone.</summary>
    public const double CloseQuietingDb = 2.0;

    /// <summary>
    /// Quieting that opens the squelch on its own while the power floor is still unknown: a
    /// channel that already had a carrier on it when the squelch started (hop mode always
    /// locks on to a live signal) has given no noise to learn the floor from.
    /// </summary>
    public const double QuietingOnlyOpenDb = 10.0;

    private const double FloorFallAlpha = 0.1;
    private const double NoiseRefDecayDbPerSecond = 1.0;
    private const int FadeInMs = 4;
    private const int FadeOutMs = 2;

    private readonly int _blockSamples;
    private readonly int _hangBlocks;
    private readonly double _floorRisePerBlock;
    private readonly double _noiseRefDecayPerBlock;
    private readonly double _fadeInStep;
    private readonly double _fadeOutStep;
    private readonly int _fadeOutSamples;

    // High-pass that isolates discriminator noise above the voice band.
    private readonly Biquad _noiseHp1;
    private readonly Biquad _noiseHp2;

    // Block accumulators.
    private double _blockPower;
    private double _blockNoise;
    private int _blockCount;

    private double? _floorDb;

    // The floor is seeded only after this many consecutive noise-like blocks, from their
    // minimum, so a single odd block (a filter start-up transient, a carrier's first ramp)
    // can't become the floor.
    private const int FloorSeedBlocks = 10;
    private int _seedRun;
    private double _seedMin;
    private double? _noiseRefDb;
    private int _failingBlocks;

    // Delay line: audio and whether each sample is to be kept.
    private readonly short[] _delayAudio;
    private readonly bool[] _delayKeep;
    private int _delayPos;
    private long _written;          // samples ever written into the delay line
    private long _failStartSample;  // first sample of the current run of failing blocks
    private double _gain;

    /// <summary>Squelch threshold, in dB of SNR above the noise floor. May be changed at any time.</summary>
    public double ThresholdDb { get; set; }

    /// <summary>
    /// Monitor: pass all audio, noise included, regardless of the squelch decision — the
    /// scanner's "MON" button, for listening to a channel that is too weak to open the squelch.
    /// Does not change <see cref="IsOpen"/>, so it doesn't start activity or a recording.
    /// </summary>
    public bool Monitor { get; set; }

    /// <summary>Whether the squelch is open, as of the latest decision (ahead of the delayed audio).</summary>
    public bool IsOpen { get; private set; }

    /// <summary>Current noise-floor estimate in dB, or null before the first block.</summary>
    public double? NoiseFloorDb => _floorDb;

    /// <summary>SNR of the latest block, in dB.</summary>
    public double LastSnrDb { get; private set; }

    /// <summary>Discriminator noise quieting of the latest block, in dB.</summary>
    public double LastQuietingDb { get; private set; }

    /// <summary>How far the output audio lags the input, in samples.</summary>
    public int DelaySamples => _delayAudio.Length;

    private readonly bool _useQuieting;
    private readonly CtcssDetector? _ctcss;

    /// <summary>Creates a squelch for a stream at <paramref name="sampleRate"/>.</summary>
    /// <param name="sampleRate">Stream sample rate in Hz.</param>
    /// <param name="thresholdDb">Open threshold, in dB of SNR above the noise floor.</param>
    /// <param name="useNoiseQuieting">
    /// Require discriminator noise quieting as well as power. Only meaningful for voice FM,
    /// whose audio stops at 3 kHz; leave it off for AM and wideband FM.
    /// </param>
    /// <param name="noiseReferenceDb">
    /// The discriminator's HF noise level with no carrier, from
    /// <see cref="DiscriminatorNoiseDb"/> over simulated noise. Without it the reference is
    /// learned from the stream, which can't happen while a carrier is present.
    /// </param>
    /// <param name="ctcssHz">Optional receive tone in Hz for narrow or wide voice FM.</param>
    public AnalogSquelch(int sampleRate, double thresholdDb, bool useNoiseQuieting = true,
        double? noiseReferenceDb = null, double? ctcssHz = null)
    {
        ThresholdDb = thresholdDb;
        _useQuieting = useNoiseQuieting;
        if (ctcssHz is double hz) _ctcss = new CtcssDetector(sampleRate, hz);
        _noiseRefDb = noiseReferenceDb;
        _blockSamples = sampleRate * BlockMs / 1000;
        _hangBlocks = CloseHangMs / BlockMs;
        double blocksPerSecond = 1000.0 / BlockMs;
        _floorRisePerBlock = FloorRiseDbPerSecond / blocksPerSecond;
        _noiseRefDecayPerBlock = NoiseRefDecayDbPerSecond / blocksPerSecond;
        _fadeInStep = 1.0 / (sampleRate * FadeInMs / 1000.0);
        _fadeOutSamples = sampleRate * FadeOutMs / 1000;
        _fadeOutStep = 1.0 / _fadeOutSamples;

        _noiseHp1 = Biquad.HighPass(sampleRate, 4000, 0.54119610);
        _noiseHp2 = Biquad.HighPass(sampleRate, 4000, 1.30656296);

        // Long enough that a confirmed close can still reach back to where it began.
        int delay = (_hangBlocks + 1) * _blockSamples;
        _delayAudio = new short[delay];
        _delayKeep = new bool[delay];
    }

    /// <summary>
    /// Runs the squelch over one stretch of samples. Every input sample produces exactly one
    /// output sample, <see cref="DelaySamples"/> later, silenced while the squelch is closed.
    /// </summary>
    /// <param name="power">In-channel power (|IQ|²) per sample, from the channelizer.</param>
    /// <param name="discriminator">Raw s16le discriminator output, before any audio filter.</param>
    /// <param name="audio">The audio to gate (normally the filtered discriminator output), s16le.</param>
    /// <param name="output">Receives the delayed, gated audio; same length as <paramref name="audio"/>.</param>
    /// <param name="sampleCount">Samples to process.</param>
    /// <returns>True if any output sample in this call is audible (gain above zero).</returns>
    public bool Process(ReadOnlySpan<float> power, ReadOnlySpan<byte> discriminator,
                        ReadOnlySpan<byte> audio, Span<byte> output, int sampleCount)
    {
        bool anyAudible = false;
        for (int i = 0; i < sampleCount; i++)
        {
            // Measure.
            double d = (short)(discriminator[2 * i] | (discriminator[2 * i + 1] << 8)) / 32768.0;
            _ctcss?.Push(d);
            double hf = _noiseHp2.Process(_noiseHp1.Process(d));
            _blockPower += power[i];
            _blockNoise += hf * hf;

            // Write the input sample into the delay line, reading out the oldest first.
            int pos = _delayPos;
            short delayed = _delayAudio[pos];
            bool keep = _delayKeep[pos];
            _delayAudio[pos] = (short)(audio[2 * i] | (audio[2 * i + 1] << 8));
            _delayKeep[pos] = IsOpen || Monitor;
            _delayPos = pos + 1 == _delayAudio.Length ? 0 : pos + 1;
            _written++;

            if (++_blockCount == _blockSamples) Decide();

            // Ramp toward the delayed sample's keep flag, then emit.
            if (keep) _gain = Math.Min(1.0, _gain + _fadeInStep);
            else _gain = Math.Max(0.0, _gain - _fadeOutStep);

            short y = _gain <= 0 ? (short)0 : (short)Math.Round(delayed * _gain);
            if (_gain > 0) anyAudible = true;
            output[2 * i] = (byte)(y & 0xFF);
            output[2 * i + 1] = (byte)((y >> 8) & 0xFF);
        }
        return anyAudible;
    }

    /// <summary>Makes the open/close decision for the block just completed.</summary>
    private void Decide()
    {
        double powerDb = 10.0 * Math.Log10(_blockPower / _blockCount + 1e-20);
        double noiseDb = 10.0 * Math.Log10(_blockNoise / _blockCount + 1e-20);
        _blockPower = 0;
        _blockNoise = 0;
        _blockCount = 0;

        // No-carrier discriminator noise: the upper envelope of the HF noise level. Rises at
        // once, decays slowly, and like the power floor is frozen while open, so a long
        // transmission can't erode its own quieting margin.
        if (_noiseRefDb is not double r || noiseDb > r) _noiseRefDb = noiseDb;
        else if (!IsOpen) _noiseRefDb = r - _noiseRefDecayPerBlock;
        double quieting = _noiseRefDb.Value - noiseDb;

        // The power floor is only ever learned from blocks that look like noise. With the
        // quieting test available, a quieted block is a carrier and must not become the floor.
        bool noiseLike = !_useQuieting || quieting < OpenQuietingDb;
        if (_floorDb is null && !IsOpen)
        {
            if (!noiseLike) _seedRun = 0;
            else
            {
                _seedMin = _seedRun++ == 0 ? powerDb : Math.Min(_seedMin, powerDb);
                if (_seedRun >= FloorSeedBlocks) _floorDb = _seedMin;
            }
        }
        double snr = _floorDb is double f ? powerDb - f : double.NaN;
        LastSnrDb = snr;
        LastQuietingDb = quieting;

        if (!IsOpen)
        {
            bool open = _floorDb is null
                ? _useQuieting && quieting >= QuietingOnlyOpenDb
                : snr >= ThresholdDb && (!_useQuieting || quieting >= OpenQuietingDb);
            if (open && _ctcss?.Present != false)
            {
                IsOpen = true;
                _failingBlocks = 0;
                // Audio is kept from the next sample on. The block that just passed is not:
                // the carrier rose somewhere inside it, so its start is noise, and off air that
                // came through as a few-ms "tk" at the start of every call. Radios send carrier
                // well before speech, so nothing said is lost.
            }
            else if (_floorDb is double floor && noiseLike)
            {
                // Minimum statistics, only while quiet.
                _floorDb = powerDb < floor
                    ? floor + FloorFallAlpha * (powerDb - floor)
                    : floor + Math.Min(_floorRisePerBlock, powerDb - floor);
            }
            return;
        }

        bool failing = _floorDb is null
            ? quieting < CloseQuietingDb
            : snr < ThresholdDb - HysteresisDb || (_useQuieting && quieting < CloseQuietingDb);
        if (!failing && _ctcss?.Present != false)
        {
            _failingBlocks = 0;
            return;
        }

        if (_failingBlocks++ == 0) _failStartSample = _written - _blockSamples;
        if (_failingBlocks >= _hangBlocks)
        {
            IsOpen = false;
            _failingBlocks = 0;
            // Retroactively mute everything since the carrier went away. The carrier dropped
            // somewhere inside the block before the first failing one (its average still
            // passed), and the fade-out runs on past the mute point, so the mute starts one
            // block and one fade earlier. Without that, a real capture let 3-7 ms of full-level
            // noise through at the end of every call. The cost is the last ~7 ms of carrier,
            // after the talker has stopped. While monitoring, everything stays audible.
            if (!Monitor) MarkKeep(_failStartSample - _blockSamples - _fadeOutSamples, false);
        }
    }

    /// <summary>
    /// Mean-square level, in dB, of s16le discriminator output above 4 kHz: the noise measure
    /// the squelch uses. Run over the discriminator's response to pure noise, it gives the
    /// no-carrier reference for <see cref="AnalogSquelch(int, double, bool, double?, double?)"/>.
    /// </summary>
    public static double DiscriminatorNoiseDb(ReadOnlySpan<byte> pcm, int sampleRate, int skipSamples = 0)
    {
        var hp1 = Biquad.HighPass(sampleRate, 4000, 0.54119610);
        var hp2 = Biquad.HighPass(sampleRate, 4000, 1.30656296);
        double sum = 0;
        int n = 0;
        for (int i = 0; i + 1 < pcm.Length; i += 2)
        {
            double y = hp2.Process(hp1.Process((short)(pcm[i] | (pcm[i + 1] << 8)) / 32768.0));
            if (i / 2 < skipSamples) continue;
            sum += y * y;
            n++;
        }
        return 10.0 * Math.Log10(sum / Math.Max(1, n) + 1e-20);
    }

    /// <summary>Sets the keep flag on every sample still in the delay line from <paramref name="fromSample"/> on.</summary>
    private void MarkKeep(long fromSample, bool keep)
    {
        long oldest = _written - _delayAudio.Length;
        long start = Math.Max(fromSample, oldest);
        for (long s = start; s < _written; s++)
        {
            int idx = (int)(((_delayPos - (_written - s)) % _delayAudio.Length + _delayAudio.Length) % _delayAudio.Length);
            _delayKeep[idx] = keep;
        }
    }
}
