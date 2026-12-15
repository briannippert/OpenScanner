using OpenScanner.Server.DSP;
using Xunit;

namespace OpenScanner.Tests.DSP;

public class CtcssTests
{
    [Theory]
    [InlineData(136.5, 136.5, true)]
    [InlineData(136.5, 136.9, true)]
    [InlineData(136.5, 131.8, false)]
    [InlineData(136.5, 141.3, false)]
    [InlineData(69.3, 67, false)]
    [InlineData(250.3, 250.3, true)]
    [InlineData(136.5, 0, false)]
    public void GatesCarrierAndClosesWhenToneStops(double target, double sent, bool expected)
    {
        const int rate = 48000;
        var gate = new AnalogSquelch(rate, 10, noiseReferenceDb: -15, ctcssHz: target);
        var power = Enumerable.Repeat(1f, 960).ToArray();
        byte[] pcm = new byte[1920], output = new byte[1920];
        bool audible = false;
        for (int b = 0; b < 80; b++)
        {
            for (int i = 0; i < power.Length; i++)
            {
                double t = 2 * Math.PI * (b * power.Length + i) / rate;
                double v = 6000 * Math.Sin(750 * t) + (b < 40 ? 1800 * Math.Sin(sent * t) : 0);
                BitConverter.TryWriteBytes(pcm.AsSpan(2 * i), (short)v);
            }
            bool keep = gate.Process(power, pcm, pcm, output, power.Length);
            if (b < 40) audible |= keep;
            if (b == 39) Assert.Equal(expected, gate.IsOpen);
        }
        Assert.Equal(expected, audible);
        Assert.False(gate.IsOpen);
    }
}
