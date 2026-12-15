using OpenScanner.Server.Devices;
using OpenScanner.Server.DSP;
using Xunit;

namespace OpenScanner.Tests.DSP;

public class P25AutoSelectorTests
{
    [Fact]
    public void SinglePhaseMatchesAndShortFadesDoNotSwitchModes()
    {
        var selector = new P25AutoSelector();
        for (int i = 0; i < 100; i++) Assert.False(selector.Choose(i % 2 == 0));
        Assert.False(selector.Choose(true));
        Assert.True(selector.Choose(true));
        for (int i = 0; i < 50; i++) Assert.True(selector.Choose(false));
        Assert.True(selector.Choose(true));
        for (int i = 0; i < 14; i++) Assert.True(selector.Choose(false));
        Assert.False(selector.Choose(false));
        selector.Reset();
        Assert.False(selector.Choose(false));
    }

    [Fact]
    public void ValidFramesHoldC4fmAndRepeatedErrorsTriggerATrial()
    {
        var selector = new P25AutoSelector();
        var diagnostics = new ChannelDiagnostics(true, selector);
        void Frame(bool valid)
        {
            diagnostics.Metadata("Sync: +P25p1 NAC/CC: 123; LDU1");
            diagnostics.Metadata(valid ? "Group Voice Channel User - Group 1" : "LCW FEC ERR");
        }
        Frame(true);
        for (int i = 0; i < 45; i++) Assert.False(selector.Choose(true));
        Frame(false);
        Assert.False(selector.Choose(false));
        Frame(false);
        Assert.False(selector.Choose(false));
        diagnostics.Metadata("Sync: +P25p1 NAC/CC: 123; LDU2");
        diagnostics.Metadata("LDU2 FEC ERR");
        Assert.True(selector.Choose(false));
        for (int i = 0; i < 30; i++) Assert.True(selector.Choose(false));
        selector.Reset();
        Assert.False(selector.Choose(false));
    }

    [Fact]
    public void ErrorsDoNotAccumulateAcrossSilenceOrValidFrames()
    {
        var selector = new P25AutoSelector();
        foreach (var valid in new[] { false, false, true, false, false })
        {
            selector.Report(valid);
            Assert.False(selector.Choose(false));
        }
        for (int i = 0; i < 65; i++) Assert.False(selector.Choose(false));
        selector.Report(false);
        Assert.False(selector.Choose(false));
    }

    [Theory]
    [InlineData("P25", "p25-narrow", 3000)]
    [InlineData("P25", "narrow", 6250)]
    [InlineData("P25", null, 6250)]
    [InlineData("DMR", "p25-narrow", 6250)]
    public void NarrowOnlyAffectsExplicitP25Channels(string mode, string? bandwidth, double cutoff)
    {
        Assert.Equal((cutoff, 5000d), ChannelPipeline.FilterProfile(mode, bandwidth));
    }
}
