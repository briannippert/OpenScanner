using Microsoft.Extensions.Logging.Abstractions;
using OpenScanner.Server.Decoders;
using OpenScanner.Server.Models;
using Xunit;

namespace OpenScanner.Tests.Decoders;

/// <summary>
/// Pins the rtl_fm front-end flags. These are one-character options buried in long shell
/// pipelines, easy to lose in a refactor and invisible when lost — the radio simply receives
/// worse. Each assertion here corresponds to a specific reception defect.
/// </summary>
public class DecoderCommandLineTests
{
    private static readonly Channel Vhf = new() { Frequency = 155.460, Mode = "P25", AlphaTag = "TEST" };

    private static string CommandFor(DSDBase decoder, SdrTuning? tuning = null)
    {
        decoder.Tuning = tuning ?? new SdrTuning(GainDb: 38.5, Ppm: -27);
        return decoder.GetCommandLine(Vhf);
    }

    private static DSDBase[] AllDecoders() =>
    [
        new P25(NullLogger<P25>.Instance),
        new DMR(NullLogger<DMR>.Instance),
    ];

    /// <summary>
    /// rtl_fm's own help calls the default downsample roll-off "bad". For 12.5 kHz channels
    /// that roll-off decides whether the neighbouring transmitter is audible underneath.
    /// </summary>
    [Fact]
    public void EveryDecoder_EnablesTheLowLeakageDownsampleFilter()
    {
        foreach (var decoder in AllDecoders())
            Assert.Contains("-F 9", CommandFor(decoder));
    }

    /// <summary>
    /// Frequency correction used to be hardcoded to "-p 0". A generic dongle is commonly
    /// 20-60 ppm out, which at VHF puts the signal outside a narrowband passband entirely.
    /// </summary>
    [Fact]
    public void EveryDecoder_PassesTheConfiguredPpm()
    {
        foreach (var decoder in AllDecoders())
        {
            var cmd = CommandFor(decoder);
            Assert.Contains("-p -27", cmd);
            Assert.DoesNotContain("-p 0 ", cmd);
        }
    }

    /// <summary>
    /// Gain was hardcoded at 42 in three decoders and 45 in the fourth, while the wideband
    /// scan that decides when to hand off ran at 20 — so detection was ~22 dB deafer than
    /// reception, and a signal could be perfectly listenable yet never found.
    /// </summary>
    [Fact]
    public void EveryDecoder_PassesTheConfiguredGain()
    {
        foreach (var decoder in AllDecoders())
        {
            var cmd = CommandFor(decoder);
            Assert.Contains("-g 38.5", cmd);
            Assert.DoesNotContain("-g 42", cmd);
            Assert.DoesNotContain("-g 45", cmd);
        }
    }

    [Fact]
    public void EveryDecoder_EnablesDcBlocking()
    {
        foreach (var decoder in AllDecoders())
            Assert.Contains("-E dc", CommandFor(decoder));
    }

    /// <summary>
    /// The regression this exists to prevent: squelch in front of dsd-fme. rtl_fm's squelch
    /// gates the sample stream, and a digital decoder needs a continuous one to hold symbol
    /// sync. P25 shipped "-l 50" for years.
    /// </summary>
    [Theory]
    [InlineData("P25")]
    [InlineData("DMR")]
    public void DigitalDecoders_NeverSquelchAheadOfDsdFme(string mode)
    {
        DSDBase decoder = mode == "P25"
            ? new P25(NullLogger<P25>.Instance)
            : new DMR(NullLogger<DMR>.Instance);

        var cmd = CommandFor(decoder);
        Assert.Contains("-l 0", cmd);
        Assert.DoesNotContain("-l 50", cmd);
    }

    /// <summary>
    /// Analog voice runs on rtl_sdr and the in-process DSP chain, not rtl_fm. Its capture still
    /// has to carry the configured gain, ppm and device, and must tune off the channel so it
    /// doesn't sit on the tuner's DC spike.
    /// </summary>
    [Theory]
    [InlineData("NFM")]
    [InlineData("AM")]
    public void AnalogDecoders_CaptureWithTheConfiguredTuning_OffsetFromTheChannel(string mode)
    {
        InProcessAnalogDecoder decoder = mode == "NFM"
            ? new NFM(NullLogger<NFM>.Instance)
            : new AM(NullLogger<AM>.Instance);
        decoder.Tuning = new SdrTuning(GainDb: 38.5, Ppm: -27, DeviceIndex: 1);

        var args = decoder.GetCaptureArgs(Vhf);
        Assert.Contains("-g 38.5", args);
        Assert.Contains("-p -27", args);
        Assert.Contains("-d 1", args);
        Assert.Contains($"-s {InProcessAnalogDecoder.CaptureRate}", args);
        Assert.Contains("-f 155.31M", args); // 155.460 - 0.150
        Assert.DoesNotContain("-l ", args);  // squelch is the in-process one now
    }

    /// <summary>A comma-decimal locale must not reach rtl_sdr as "155,31M".</summary>
    [Fact]
    public void AnalogCaptureFrequency_IsCultureInvariant()
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
            var args = new NFM(NullLogger<NFM>.Instance).GetCaptureArgs(Vhf);
            Assert.Contains("-f 155.31M", args);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previous;
        }
    }

    /// <summary>
    /// In parallel FastScan the caller supplies channelized samples over stdin, so the decoder
    /// must not launch a second rtl_fm and fight for the USB device.
    /// </summary>
    [Fact]
    public void WithAnInputSource_NoRtlFmIsLaunched()
    {
        var decoder = new P25(NullLogger<P25>.Instance) { InputSource = "cat -" };
        var cmd = CommandFor(decoder);

        Assert.DoesNotContain("rtl_fm", cmd);
        Assert.Contains(" -i - -o - ", cmd);
        Assert.Equal(!OperatingSystem.IsWindows(), cmd.Contains(DSDBase.StdinSource));
    }

    /// <summary>The desktop app's tools can be in a folder with spaces, and bash eats backslashes.</summary>
    [Theory]
    [InlineData("/usr/bin/rtl_fm", false, "/usr/bin/rtl_fm")]
    [InlineData("/Volumes/My Apps/rtl_fm", false, "'/Volumes/My Apps/rtl_fm'")]
    [InlineData("/home/o'neil/rtl_fm", false, @"'/home/o'\''neil/rtl_fm'")]
    [InlineData(@"C:\tools\rtl_fm.exe", true, "C:/tools/rtl_fm.exe")]
    [InlineData(@"C:\Users\Ann Lee\rtl_fm.exe", true, "'C:/Users/Ann Lee/rtl_fm.exe'")]
    public void ToolPaths_AreOneWordInTheShell(string path, bool windows, string expected) =>
        Assert.Equal(expected, OpenScanner.Server.PlatformTools.ShellWord(path, windows));

    /// <summary>dsd-fme's Windows build comes with a bash but no cat, so there it reads stdin itself.</summary>
    [Fact]
    public void OnWindows_DsdFmeReadsStdinItself()
    {
        Assert.Equal("", DSDBase.SourceStage(DSDBase.StdinSource, windows: true));
        Assert.EndsWith("rtl_fm -f 155M - | ", DSDBase.SourceStage("rtl_fm -f 155M -", windows: true));
        Assert.EndsWith("cat - | ", DSDBase.SourceStage(DSDBase.StdinSource, windows: false));
    }

    /// <summary>Default tuning is AUTO gain and no correction, matching rtl_fm's own defaults.</summary>
    [Fact]
    public void DefaultTuning_SelectsAutoGainAndNoCorrection()
    {
        Assert.Equal("-g 0 -p 0 -F 9 -E dc", new SdrTuning().RtlFmArgs());
    }

    /// <summary>
    /// Arguments are built with the invariant culture: on a locale that formats decimals with
    /// a comma, "38,5" would be parsed by rtl_fm as 38 and the fractional part silently lost.
    /// </summary>
    [Fact]
    public void FractionalValues_UseInvariantFormatting()
    {
        var previous = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
            Assert.Equal("-g 38.5 -p -1.25 -F 9 -E dc", new SdrTuning(38.5, -1.25).RtlFmArgs());
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = previous;
        }
    }

    /// <summary>
    /// With several dongles attached each capture has to name its own. Without -d every
    /// decoder would open index 0, stealing the dongle another SDR is scanning on.
    /// </summary>
    [Fact]
    public void EveryDecoder_PassesTheDeviceIndex()
    {
        foreach (var decoder in AllDecoders().Append(new WFM(NullLogger<WFM>.Instance)))
            Assert.Contains("-d 2 ", CommandFor(decoder, new SdrTuning(30, 5, DeviceIndex: 2)));
    }

    /// <summary>No device index keeps the command lines exactly as they were for one dongle.</summary>
    [Fact]
    public void NoDeviceIndex_OmitsTheDeviceFlag()
    {
        foreach (var decoder in AllDecoders())
            Assert.DoesNotContain("-d ", CommandFor(decoder));
    }

    /// <summary>WFM used to hardcode "-g 42 -p 0", ignoring the configured gain and ppm.</summary>
    [Fact]
    public void Wfm_UsesTheConfiguredTuning()
    {
        var cmd = CommandFor(new WFM(NullLogger<WFM>.Instance));
        Assert.Contains("-g 38.5 -p -27", cmd);
        Assert.DoesNotContain("-g 42", cmd);
    }

    [Fact]
    public void CaptureArgs_PutTheDeviceFirst()
    {
        Assert.Equal("-d 1 -g 0 -p 0", new SdrTuning(DeviceIndex: 1).CaptureArgs());
        Assert.Equal("-g 0 -p 0", new SdrTuning().CaptureArgs());
    }

    private static string DmrCommandFor(int? slot = null, int? talkgroup = null) =>
        new DMR(NullLogger<DMR>.Instance).GetCommandLine(
            new Channel { Frequency = 451.0, Mode = "DMR", AlphaTag = "DMR", DmrSlot = slot, DmrTalkgroup = talkgroup });

    /// <summary>
    /// -V 1 used to be hardcoded, so a channel configured for slot 2 never produced audio.
    /// No slot configured means voice both slots.
    /// </summary>
    [Theory]
    [InlineData(1, "-V 1")]
    [InlineData(2, "-V 2")]
    [InlineData(null, "-V 3")]
    public void Dmr_VoicesTheConfiguredSlot(int? slot, string expected)
    {
        Assert.Contains(expected, DmrCommandFor(slot));
    }

    /// <summary>
    /// No TG hold: it mutes audio until dsd-fme has decoded the call's talkgroup, and the
    /// scanner joins calls late, so held channels played silence. The filter lives in the parser.
    /// </summary>
    [Fact]
    public void Dmr_DoesNotUseTgHold()
    {
        Assert.DoesNotContain("-I ", DmrCommandFor(1, talkgroup: 763901));
    }

    /// <summary>
    /// dsd-fme copies a lone slot's voice to both stereo channels, so the downmix is already
    /// full level; the old volume=2.0 clipped every call.
    /// </summary>
    [Fact]
    public void Dmr_DoesNotDoubleTheDownmix()
    {
        var cmd = DmrCommandFor(1);
        Assert.DoesNotContain("volume=2.0", cmd);
        Assert.Contains("-ac 2", cmd);
    }
}
