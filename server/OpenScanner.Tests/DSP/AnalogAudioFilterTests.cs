using OpenScanner.Server.Devices;
using OpenScanner.Server.DSP;
using Xunit;

namespace OpenScanner.Tests.DSP;

public class AnalogAudioFilterTests
{
    private const int Rate = 48000;

    /// <summary>Steady-state gain of the filter for a sine, in dB, measured after the transient.</summary>
    private static double GainDb(AnalogAudioFilter filter, double hz, double amplitude = 0.05)
    {
        int settle = Rate / 2, measure = Rate / 2;
        double inPower = 0, outPower = 0;
        for (int n = 0; n < settle + measure; n++)
        {
            double x = amplitude * Math.Sin(2 * Math.PI * hz * n / Rate);
            double y = filter.Apply(x);
            if (n < settle) continue;
            inPower += x * x;
            outPower += y * y;
        }
        return 10 * Math.Log10(outPower / inPower);
    }

    private static AnalogAudioFilter Fm() => new(Rate, AnalogAudioFilter.NfmDeemphasisSeconds);

    [Fact]
    public void DeemphasisIsUnityAtOneKilohertz()
    {
        Assert.InRange(GainDb(Fm(), 1000), -1.0, 1.0);
    }

    /// <summary>
    /// Relative to 1 kHz voice. CTCSS is sent at roughly a fifth of voice deviation, so on top
    /// of these figures it starts another ~14 dB down.
    /// </summary>
    [Theory]
    [InlineData(67.0, -40)]   // lowest standard CTCSS tone
    [InlineData(100.0, -40)]
    [InlineData(156.7, -25)]
    [InlineData(203.5, -15)]
    public void RemovesCtcssTones(double toneHz, double maxRelDb)
    {
        double rel = GainDb(Fm(), toneHz) - GainDb(Fm(), 1000);
        Assert.True(rel < maxRelDb, $"{toneHz} Hz CTCSS only {rel:F1} dB down");
    }

    [Theory]
    [InlineData(5000.0)]
    [InlineData(8000.0)]
    [InlineData(15000.0)]
    public void RemovesHissAboveTheVoiceBand(double hz)
    {
        double rel = GainDb(Fm(), hz) - GainDb(Fm(), 1000);
        Assert.True(rel < -20, $"{hz} Hz only {rel:F1} dB down");
    }

    [Fact]
    public void AmPathHasNoDeemphasisTilt()
    {
        var am = new AnalogAudioFilter(Rate, deemphasisSeconds: 0);
        double at500 = GainDb(am, 500), at2500 = GainDb(new AnalogAudioFilter(Rate, 0), 2500);
        Assert.InRange(at500 - at2500, -1.5, 1.5);
    }

    [Fact]
    public void SoftLimiterIsLinearBelowKneeAndBounded()
    {
        Assert.Equal(0.5, AnalogAudioFilter.SoftLimit(0.5), 12);
        Assert.Equal(-0.5, AnalogAudioFilter.SoftLimit(-0.5), 12);
        double prev = 0;
        for (double x = 0; x <= 10; x += 0.01)
        {
            double y = AnalogAudioFilter.SoftLimit(x);
            Assert.True(y <= 1.0 && y >= prev, $"limit({x}) = {y}");
            prev = y;
        }
    }

    [Fact]
    public void ProcessKeepsPcmInRangeWhenOverdriven()
    {
        var filter = new AnalogAudioFilter(Rate, AnalogAudioFilter.NfmDeemphasisSeconds, gain: 8);
        var pcm = new byte[Rate * 2];
        for (int n = 0; n < Rate; n++)
        {
            short s = (short)(30000 * Math.Sin(2 * Math.PI * 1000 * n / Rate));
            pcm[2 * n] = (byte)s; pcm[2 * n + 1] = (byte)(s >> 8);
        }
        filter.Process(pcm, pcm.Length);
        // Bounded by the limiter: no wrap-around from overflowing a short.
        for (int n = Rate / 2; n < Rate; n++)
        {
            short s = (short)(pcm[2 * n] | (pcm[2 * n + 1] << 8));
            Assert.InRange(s, -32767, 32767);
        }
    }

    [Theory]
    [InlineData("NFM", null, 6500, 5000)]
    [InlineData("NFM", "wide", 9000, 10000)]
    [InlineData("FM", null, 9000, 10000)]
    [InlineData("FM", "narrow", 6500, 5000)]
    [InlineData("fm", "NARROW", 6500, 5000)]
    public void FmProfileFollowsBandwidth(string mode, string? bandwidth, double cutoff, double scaleRef)
    {
        var (c, s) = ChannelPipeline.FilterProfile(mode, bandwidth);
        Assert.Equal(cutoff, c);
        Assert.Equal(scaleRef, s);
    }

    [Theory]
    [InlineData("P25")]
    [InlineData("DMR")]
    [InlineData("WFM")]
    public void NoVoiceFilterForDigitalOrUnknownModes(string mode)
    {
        Assert.Null(ChannelPipeline.CreateAudioFilter(mode, Rate));
    }
}
