using OpenScanner.Server.Devices;
using Xunit;

namespace OpenScanner.Tests.Devices;

public class OverloadMeterTests
{
    private const int Rate = 10_000;
    private const int Block = Rate * 2 / 10;

    /// <summary>A tenth of a second of mid-scale samples with the first ones at the rails.</summary>
    private static byte[] Samples(int clipped)
    {
        var iq = new byte[Block];
        Array.Fill(iq, (byte)127);
        for (int i = 0; i < clipped; i++) iq[i] = i % 2 == 0 ? (byte)0 : (byte)255;
        return iq;
    }

    [Fact]
    public void HasNoReadingUntilABlockIsComplete()
    {
        var meter = new OverloadMeter();
        meter.Observe(Samples(Block)[..(Block / 2)], Rate, 0);
        Assert.Null(meter.ClippedPercent);
        meter.Observe(Samples(0)[..(Block / 2)], Rate, 0);
        Assert.Equal(50, meter.ClippedPercent);
    }

    [Fact]
    public void CleanSamplesReadZero()
    {
        var meter = new OverloadMeter();
        meter.Observe(Samples(0), Rate, 0);
        Assert.Equal(0, meter.ClippedPercent);
    }

    [Fact]
    public void RemembersABriefOverloadThenForgetsIt()
    {
        var meter = new OverloadMeter();
        meter.Observe(Samples(Block / 5), Rate, 1000);
        long window = (long)OverloadMeter.Window.TotalMilliseconds;
        for (long t = 1100; t < window; t += 5000) meter.Observe(Samples(0), Rate, t);
        Assert.Equal(20, meter.ClippedPercent);

        meter.Observe(Samples(0), Rate, window + 10_000);
        Assert.Equal(0, meter.ClippedPercent);
    }
}
