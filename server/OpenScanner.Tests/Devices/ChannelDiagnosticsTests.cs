using OpenScanner.Server.Devices;
using OpenScanner.Server.Models;
using Xunit;

namespace OpenScanner.Tests.Devices;

public class ChannelDiagnosticsTests
{
    [Theory]
    [InlineData(154.93125, "154931250")]
    [InlineData(158.5725, "158572500")]
    [InlineData(151.26, "151260000")]
    public void CaptureUsesExactHz(double mhz, string expected) =>
        Assert.Equal(expected, SdrTuning.CenterHz(mhz));

    [Fact]
    public void RecordedP25MetadataEnablesCalibrationOnlyDuringVoice()
    {
        var meter = new ChannelDiagnostics(true);
        long now = Environment.TickCount64;
        meter.Observe(now - 300, false, -45, 0);
        meter.Observe(now - 150, true, -18, 99);
        Assert.Null(meter.Reading);
        foreach (var line in OffAirFixtures.ReadLog(OffAirFixtures.P25)) meter.Metadata(line);
        Assert.Equal(new ChannelQuality(10, 0, 10, 0), meter.Quality);
        now = Environment.TickCount64;
        meter.Observe(now, true, -18, 15);
        meter.Observe(now + 600, true, -18, 700);
        Assert.Equal(new CalibrationReading(1, 15, 0), meter.Reading);
    }

    [Fact]
    public void OffsetRejectsSilenceOutliersAndStaleMeasurements()
    {
        var meter = new ChannelDiagnostics(false);
        meter.Observe(100, false, -40, 0);
        meter.Observe(200, true, -39, 450);
        Assert.Null(meter.Reading);
        for (int i = 0; i < 60; i++)
            meter.Observe(300 + 100 * i, true, -20, i % 5 == 0 ? 2200 : -155);
        Assert.Equal(new CalibrationReading(51, -155, 0), meter.Reading);
        meter.Observe(310000, false, -40, 10);
        Assert.Null(meter.Reading);
    }

    [Fact]
    public void SnrIsTheMedianPeakOfRecentTransmissions()
    {
        var meter = new ChannelDiagnostics(false);
        long now = 0;
        void Call(double peak)
        {
            meter.Observe(now += 100, false, -50, 0);
            meter.Observe(now += 100, true, -50 + peak / 2, 0);
            meter.Observe(now += 100, true, -50 + peak, 0);
        }
        Call(10);
        Assert.Null(meter.SnrDb); // still on the air
        Call(30);
        Call(12);
        meter.Observe(now + 100, false, -50, 0);
        Assert.Equal(12, meter.SnrDb!.Value, 0.2);
    }

    [Fact]
    public void LinkStatisticsIgnoreTerminatorsAndKeepLastHundredChecks()
    {
        var meter = new ChannelDiagnostics(true);
        meter.Metadata("Sync: +P25p1 TDU");
        meter.Metadata("LCW FEC ERR");
        Assert.Null(meter.Quality);
        for (int i = 0; i < 101; i++)
        {
            meter.Metadata("Sync: +P25p1 NAC/CC: 827; LDU1 ");
            meter.Metadata(i < 3 ? "LCW FEC ERR" : "Group Voice Channel User - Group 1");
            meter.Metadata("LCW FEC ERR");
        }
        meter.Metadata("Sync: +P25p1 NAC/CC: 827; LDU2");
        meter.Metadata(" LDU2 FEC ERR ");
        meter.Metadata(" LDU2 FEC ERR ");
        Assert.Equal(new ChannelQuality(100, 2, 1, 1), meter.Quality);
        Assert.Null(new ChannelDiagnostics(false).Quality);
    }
}
