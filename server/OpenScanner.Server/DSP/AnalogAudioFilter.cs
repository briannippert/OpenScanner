namespace OpenScanner.Server.DSP;

/// <summary>
/// Turns raw demodulator output into listenable voice audio for analog channels, in place on
/// 48 kHz s16le PCM. The stages, in order:
///
/// <list type="number">
/// <item>De-emphasis (FM only). Voice FM transmitters pre-emphasise at 6 dB/octave, so an
/// un-de-emphasised discriminator sounds thin and harsh. FM's own noise also rises with
/// frequency, so this one filter removes most of the hiss as well. Normalised to unity at 1 kHz.</item>
/// <item>An 8th-order 300 Hz high-pass. This removes the CTCSS sub-audible tone (67–254 Hz), which
/// is otherwise an audible hum under every transmission, along with any residual DC.</item>
/// <item>A 4th-order 3.4 kHz low-pass, the edge of the voice band. Everything above it on an
/// analog voice channel is noise.</item>
/// <item>Make-up gain, then a soft limiter instead of a hard clip, so over-deviated audio rounds
/// off rather than buzzing.</item>
/// </list>
///
/// Digital modes must never pass through this: dsd-fme needs the raw discriminator output.
/// </summary>
public sealed class AnalogAudioFilter
{
    /// <summary>De-emphasis time constant for narrowband land-mobile FM voice.</summary>
    public const double NfmDeemphasisSeconds = 750e-6;

    private const double HighPassHz = 300;
    private const double LowPassHz = 3400;

    /// <summary>Level below which the limiter passes audio untouched.</summary>
    private const double LimiterKnee = 0.7;

    private readonly double _deemphAlpha; // 0 disables de-emphasis
    private double _deemphState;
    private readonly double _gain;
    private readonly Biquad[] _stages;

    /// <summary>
    /// Creates an analog audio filter.
    /// </summary>
    /// <param name="sampleRate">PCM sample rate in Hz.</param>
    /// <param name="deemphasisSeconds">De-emphasis time constant, or 0 for none (AM).</param>
    /// <param name="gain">Make-up gain applied before the limiter.</param>
    public AnalogAudioFilter(int sampleRate, double deemphasisSeconds, double gain = 1.0)
    {
        if (deemphasisSeconds > 0)
        {
            _deemphAlpha = 1.0 - Math.Exp(-1.0 / (deemphasisSeconds * sampleRate));
            // The one-pole low-pass would otherwise leave 1 kHz well down; bring it back to unity.
            double w = 2.0 * Math.PI * 1000.0 * deemphasisSeconds;
            gain *= Math.Sqrt(1.0 + w * w);
        }
        _gain = gain;

        _stages = new[]
        {
            // 8th-order Butterworth high-pass as four biquads. De-emphasis lifts the low end by
            // ~11 dB relative to 1 kHz, so CTCSS needs the steep slope to end up inaudible.
            Biquad.HighPass(sampleRate, HighPassHz, 0.50979558),
            Biquad.HighPass(sampleRate, HighPassHz, 0.60134489),
            Biquad.HighPass(sampleRate, HighPassHz, 0.89997622),
            Biquad.HighPass(sampleRate, HighPassHz, 2.56291545),
            // 4th-order Butterworth low-pass as two biquads.
            Biquad.LowPass(sampleRate, LowPassHz, 0.54119610),
            Biquad.LowPass(sampleRate, LowPassHz, 1.30656296),
        };
    }

    /// <summary>
    /// Filters <paramref name="count"/> bytes of s16le PCM in place. The count must be even.
    /// Call on every chunk, squelched or not, so the filter state stays continuous.
    /// </summary>
    public void Process(byte[] pcm, int count)
    {
        for (int i = 0; i + 1 < count; i += 2)
        {
            double x = (short)(pcm[i] | (pcm[i + 1] << 8)) / 32768.0;
            short y = (short)Math.Round(Apply(x) * 32767.0);
            pcm[i] = (byte)(y & 0xFF);
            pcm[i + 1] = (byte)((y >> 8) & 0xFF);
        }
    }

    /// <summary>Filters one sample in [-1, 1] and returns the limited output in [-1, 1].</summary>
    public double Apply(double x)
    {
        if (_deemphAlpha > 0)
        {
            _deemphState += _deemphAlpha * (x - _deemphState);
            x = _deemphState;
        }

        foreach (var stage in _stages) x = stage.Process(x);

        return SoftLimit(x * _gain);
    }

    /// <summary>Clears all filter state.</summary>
    public void Reset()
    {
        _deemphState = 0;
        foreach (var stage in _stages) stage.Reset();
    }

    /// <summary>
    /// Linear below the knee, then a tanh curve that approaches but never reaches full scale.
    /// </summary>
    internal static double SoftLimit(double x)
    {
        double a = Math.Abs(x);
        if (a <= LimiterKnee) return x;
        double room = 1.0 - LimiterKnee;
        double limited = LimiterKnee + room * Math.Tanh((a - LimiterKnee) / room);
        return Math.CopySign(limited, x);
    }
}
