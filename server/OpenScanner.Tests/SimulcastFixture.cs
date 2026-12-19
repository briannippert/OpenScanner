using System.Numerics;

namespace OpenScanner.Tests;

/// <summary>Remodulate the known voice call, preserving its actual framing and FEC.</summary>
internal static class SimulcastFixture
{
    public static byte[] Generate() =>
        Modulate(File.ReadAllBytes(OffAirFixtures.PathOf(OffAirFixtures.P25 + ".dibits")), 4800, echo: true);

    /// <summary>
    /// pi/4 DQPSK at the fixtures' sample rate and channel offset, with noise and 180 Hz of tuning error.
    /// </summary>
    /// <param name="echo">Adds a second site 31.25 us later.</param>
    public static byte[] Modulate(byte[] dibits, int symbolRate, bool echo)
    {
        int period = OffAirFixtures.SampleRate / symbolRate;
        var samples = new Complex[dibits.Length * period];
        // Raised cosine interpolation, roll-off 0.2, truncated at six symbols.
        var pulse = new double[12 * period + 1];
        for (int j = 0; j < pulse.Length; j++)
        {
            double t = Math.Abs(j - 6 * period) / (double)period;
            double sinc = t == 0 ? 1 : Math.Sin(Math.PI * t) / (Math.PI * t);
            pulse[j] = sinc * (t == 2.5 ? Math.PI / 4 : Math.Cos(Math.PI * 0.2 * t) / (1 - 0.16 * t * t));
        }
        int[] steps = [1, 3, -1, -3];
        int phase = 0;
        for (int k = 0; k < dibits.Length; k++)
        {
            phase = (phase + steps[dibits[k]]) & 7;
            var symbol = Complex.FromPolarCoordinates(1, phase * Math.PI / 4);
            int start = k * period;
            for (int j = 0; j < pulse.Length && start + j < samples.Length; j++)
                samples[start + j] += symbol * pulse[j];
        }

        var iq = new byte[2 * samples.Length];
        var second = echo ? Complex.FromPolarCoordinates(0.75, 1.0) : Complex.Zero;
        var noise = new Random(123);
        byte Quantize(double v) => (byte)Math.Clamp(128 + 38 * v + noise.Next(-2, 3), 0, 255);
        for (int n = 0; n < samples.Length; n++)
        {
            var signal = samples[n] + (n >= 3 ? second * samples[n - 3] : Complex.Zero);
            signal *= Complex.FromPolarCoordinates(1, 2 * Math.PI * (-25000 + 180) * n / OffAirFixtures.SampleRate);
            iq[2 * n] = Quantize(signal.Real);
            iq[2 * n + 1] = Quantize(signal.Imaginary);
        }
        return iq;
    }
}
