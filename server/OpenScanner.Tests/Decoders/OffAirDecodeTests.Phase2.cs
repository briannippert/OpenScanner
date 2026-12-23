using OpenScanner.Server.Models;
using Xunit;

namespace OpenScanner.Tests.Decoders;

/// <summary>P25 Phase 2 through the real pipeline and dsd-fme; see <see cref="Phase2Fixture"/>.</summary>
public abstract class Phase2OffAirDecodeTests : OffAirDecodeTests
{
    private protected static readonly Phase2Fixture.Call First = new(1201, 4001001), Second = new(1302, 4002002);

    protected static Channel Phase2Channel(int? slot = null, bool ids = true, string? demodulation = "auto") => new()
    {
        Frequency = ChannelMhz, Mode = "P25", AlphaTag = "Phase 2", P25Phase = 2, P25Demodulation = demodulation,
        P25Slot = slot,
        P25Wacn = ids ? Phase2Fixture.Wacn : null, P25SystemId = ids ? Phase2Fixture.SystemId : null,
        Tone = ids ? Phase2Fixture.Nac : "",
    };

    protected static Task<PipelineResult> RunPhase2(Channel channel, byte[] iq) => RunPipeline("", channel, iq);
}

/// <summary>Clear Phase 2 calls.</summary>
public class Phase2VoiceOffAirDecodeTests : Phase2OffAirDecodeTests
{
    [Theory]
    [InlineData("auto", false, 0)]
    [InlineData("auto", true, 0)]
    [InlineData("auto", false, 0.01)]
    [InlineData("lsm", true, 0)]
    public async Task Phase2_DecodesTalkgroupSourceAndVoice(string? demodulation, bool echo, double bitErrorRate)
    {
        if (!OffAirFixtures.DecoderToolsAvailable()) return;

        var r = await RunPhase2(Phase2Channel(demodulation: demodulation), Phase2Fixture.Generate(First, null, echo: echo, bitErrorRate: bitErrorRate));

        Assert.Contains(r.Activity, a => a.Src == First.Source && a.Tgt == First.Talkgroup);
        Assert.All(r.Activity, a => Assert.True(a.Tgt is null || a.Tgt == First.Talkgroup, Describe(r.Activity)));
        Assert.DoesNotContain(r.Activity, a => a.Tone == "EMRG");
        Assert.Empty(r.Encrypted);
        // 12 superframes = 4.3 s of voice. With bit errors, a burst can hold dsd-fme's automatic
        // gain down for a while, so how much of it is loud depends on the vocoder's random noise.
        r.AssertVoice(3.5, minLoudSeconds: 0.5);
        Assert.True(VoicedFraction(r.Pcm) > 0.2, $"only {VoicedFraction(r.Pcm):P0} of the audio is voiced, so it isn't speech");
        Assert.True(r.AudioSeconds < 4.8, $"{r.AudioSeconds:F1}s of audio from 4.3 s of voice");
    }
}

/// <summary>Which of the two slots is heard.</summary>
public class Phase2SlotOffAirDecodeTests : Phase2OffAirDecodeTests
{
    /// <summary>Two calls at once. A selected slot must keep out the other one; with no slot set both are heard.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Phase2_SeparatesTheSlots(int? slot)
    {
        if (!OffAirFixtures.DecoderToolsAvailable()) return;

        var r = await RunPhase2(Phase2Channel(slot), Phase2Fixture.Generate(First, Second, superframes: 6));

        var heard = r.Activity.Where(a => a.Tgt != null).Select(a => (a.Tgt, a.Src)).Distinct().Order();
        (int?, int?)[] expected = slot switch
        {
            1 => [(First.Talkgroup, First.Source)],
            2 => [(Second.Talkgroup, Second.Source)],
            _ => [(First.Talkgroup, First.Source), (Second.Talkgroup, Second.Source)],
        };
        Assert.Equal(expected, heard);
        Assert.True(r.AudioSeconds >= 1.6 && r.LoudSeconds > 0.5, $"{r.AudioSeconds:F1}s of audio, {r.LoudSeconds:F1}s of it loud"); // 6 superframes = 2.2 s
    }

    /// <summary>With the call in one slot, listening to the other must stay silent.</summary>
    [Fact]
    public async Task Phase2_OtherSlotOnly_IsSilent()
    {
        if (!OffAirFixtures.DecoderToolsAvailable()) return;

        var r = await RunPhase2(Phase2Channel(slot: 1), Phase2Fixture.Generate(null, Second, superframes: 4));

        Assert.Contains(r.Metadata, l => l.Contains("LCH 1  4V"));
        Assert.Empty(r.Activity);
        Assert.Equal(0, r.LoudSeconds);
    }

    [Fact]
    public async Task Phase2_Emergency_IsReported()
    {
        if (!OffAirFixtures.DecoderToolsAvailable()) return;

        var r = await RunPhase2(Phase2Channel(), Phase2Fixture.Generate(null, Second with { Emergency = true }, superframes: 4));

        Assert.Contains(r.Activity, a => a == (Second.Source, Second.Talkgroup, "EMRG"));
    }
}

/// <summary>What must not be played: encrypted calls, unknown systems and idle channels.</summary>
public class Phase2IdleOffAirDecodeTests : Phase2OffAirDecodeTests
{
    /// <summary>An encrypted call is reported and silent. A clear call in the other slot is still heard.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Phase2_Encrypted_IsReportedAndSilent(bool clearCallInOtherSlot)
    {
        if (!OffAirFixtures.DecoderToolsAvailable()) return;

        var encrypted = First with { Algorithm = 0x84, KeyId = 0x12 };
        var r = await RunPhase2(Phase2Channel(), Phase2Fixture.Generate(encrypted, clearCallInOtherSlot ? Second : null, superframes: 6));

        Assert.Contains("AES-256, key ID 12", r.Encrypted);
        if (clearCallInOtherSlot)
        {
            Assert.Contains(r.Activity, a => a.Tgt == Second.Talkgroup);
            // Half the usual level, since the slots are mixed and the other one is silent.
            Assert.True(r.AudioSeconds >= 1.6 && r.LoudSeconds > 0.3, $"{r.AudioSeconds:F1}s of audio, {r.LoudSeconds:F1}s of it loud");
        }
        else
        {
            Assert.Equal(0, r.AudioSeconds);
        }
    }

    /// <summary>The voice is scrambled with the system's IDs. Without them, or with wrong ones, nothing may be played or recorded.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Phase2_WithoutTheSystemIds_StaysIdle(bool wrong)
    {
        if (!OffAirFixtures.DecoderToolsAvailable()) return;

        var channel = Phase2Channel(ids: wrong);
        if (wrong) channel.Tone = "293";
        var r = await RunPhase2(channel, Phase2Fixture.Generate(First, null, superframes: 4));

        Assert.Contains(r.Metadata, l => l.Contains(wrong ? "4V" : "P2 Missing Parameters"));
        Assert.DoesNotContain(r.Activity, a => a.Tgt != null);
        if (!wrong) Assert.Equal(0, r.AudioSeconds);
    }

    [Fact]
    public async Task Phase2_IdleSlots_StayIdle()
    {
        if (!OffAirFixtures.DecoderToolsAvailable()) return;

        var r = await RunPhase2(Phase2Channel(), Phase2Fixture.Generate(null, null, superframes: 4));

        Assert.Contains(r.Metadata, l => l.Contains("MAC_IDLE"));
        Assert.Empty(r.Activity);
        Assert.Equal(0, r.AudioSeconds);
    }

    /// <summary>
    /// A real Phase 2 control channel, whose busy traffic must not look like a call. The recording isn't
    /// ours to distribute, so this runs only where it was downloaded; see TestData/OffAir/README.md.
    /// </summary>
    [Theory]
    [InlineData("auto")]
    [InlineData(null)]
    [InlineData("lsm")]
    public async Task Phase2_RealControlChannel_IsReadAndStaysIdle(string? demodulation)
    {
        if (!File.Exists(Phase2Fixture.ControlChannelPath) || !OffAirFixtures.DecoderToolsAvailable()) return;

        // No IDs: a control channel announces them.
        var r = await RunPhase2(Phase2Channel(ids: false, demodulation: demodulation), Phase2Fixture.ReadControlChannel());

        Assert.True(r.Metadata.Count(l => l.Contains("WACN: 92715; SYS: 1F8; NAC/CC: 02C")) > 20);
        int good = r.Metadata.Count(l => l.Contains(" MAC_")), bad = r.Metadata.Count(l => l.Contains("R-S ERR") || l.Contains("CRC"));
        Assert.True(good > 100 && bad * 20 < good, $"{good} good and {bad} failed control messages");
        Assert.Empty(r.Activity);
        Assert.Equal(0, r.AudioSeconds);
    }
}
