namespace OpenScanner.Server.DSP;

/// <summary>
/// Converts a stream of 8 kHz mono s16le audio to 48 kHz, the rate the recorder, tone detector and live stream use.
/// A windowed-sinc low pass at 3.7 kHz, run as six polyphase branches.
/// </summary>
public class Upsampler8To48
{
    /// <summary>Output samples per input sample.</summary>
    public const int Factor = 6;

    private const int TapsPerPhase = 24;
    private const double CutoffHz = 3700;
    private const double OutputRate = 48000;
    private static readonly double[][] Phases = Design();

    private readonly double[] _history = new double[TapsPerPhase];
    private int _position;

    /// <summary>Forgets earlier audio, at the start of a new stream.</summary>
    public void Reset() => Array.Clear(_history);

    /// <summary>Converts one block.</summary>
    public byte[] Process(ReadOnlySpan<byte> pcm8k)
    {
        int samples = pcm8k.Length / 2;
        var output = new byte[samples * Factor * 2];
        int o = 0;
        for (int i = 0; i < samples; i++)
        {
            _position = (_position + 1) % TapsPerPhase;
            _history[_position] = (short)(pcm8k[i * 2] | (pcm8k[i * 2 + 1] << 8));
            foreach (var taps in Phases)
            {
                double sum = 0;
                for (int t = 0, h = _position; t < TapsPerPhase; t++)
                {
                    sum += taps[t] * _history[h];
                    h = h == 0 ? TapsPerPhase - 1 : h - 1;
                }
                var value = (short)Math.Clamp(Math.Round(sum), short.MinValue, short.MaxValue);
                output[o++] = (byte)value;
                output[o++] = (byte)(value >> 8);
            }
        }
        return output;
    }

    private static double[][] Design()
    {
        const int length = TapsPerPhase * Factor;
        var phases = Enumerable.Range(0, Factor).Select(_ => new double[TapsPerPhase]).ToArray();
        for (int n = 0; n < length; n++)
        {
            double x = n - (length - 1) / 2.0;
            double sinc = Math.Sin(2 * Math.PI * CutoffHz / OutputRate * x) / (Math.PI * x);
            double window = 0.42 - 0.5 * Math.Cos(2 * Math.PI * n / (length - 1)) + 0.08 * Math.Cos(4 * Math.PI * n / (length - 1));
            phases[n % Factor][n / Factor] = sinc * window;
        }
        // Unity gain in every branch, so a constant input gives a constant output.
        foreach (var taps in phases)
        {
            double sum = taps.Sum();
            for (int t = 0; t < TapsPerPhase; t++) taps[t] /= sum;
        }
        return phases;
    }
}
