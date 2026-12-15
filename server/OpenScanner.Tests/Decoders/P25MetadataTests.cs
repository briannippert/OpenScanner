using Microsoft.Extensions.Logging.Abstractions;
using OpenScanner.Server.Decoders;
using Xunit;

namespace OpenScanner.Tests;

/// <summary>
/// Parses real dsd-fme stderr lines (formats from build_deps/dsd-fme/src/p25_lcw.c).
/// </summary>
public class P25MetadataTests
{
    private static (int? Src, int? Tgt, string? Tone)? Parse(string line)
    {
        var p25 = new P25(NullLogger<P25>.Instance);
        (int?, int?, string?)? result = null;
        p25.OnActivity += (src, tgt, tone) => result = (src, tgt, tone);
        p25.ParseLine(line);
        return result;
    }

    [Fact]
    public void Group_Call_Without_Emergency_Has_No_Tone()
    {
        var r = Parse("\u001b[33m Group Voice Channel User - Group 100 Source 1234\u001b[0m");
        Assert.Equal((1234, 100, (string?)null), r);
    }

    [Theory]
    [InlineData(" Emergency Group Voice Channel User - Group 100 Source 1234")]
    [InlineData("\u001b[33m Emergency Group Voice Channel User - Group 100 Source 1234\u001b[0m")]
    [InlineData("\u001b[33m Emergency Encrypted Group Voice Channel User - Group 100 Source 1234\u001b[0m")]
    public void Group_Call_With_Emergency_Flags_EMRG(string line)
    {
        Assert.Equal((1234, 100, "EMRG"), Parse(line));
    }

    [Fact]
    public void Unit_To_Unit_Emergency_Flags_EMRG()
    {
        var r = Parse("\u001b[33m Emergency Unit to Unit Voice Channel User - Target 555 Source 1234\u001b[0m");
        Assert.Equal((1234, 555, "EMRG"), r);
    }

    [Theory]
    [InlineData(" [EMERGENCY]")]
    [InlineData(" EMERGENCY ")]
    public void Emergency_Only_Line_Still_Raises_Activity(string line)
    {
        Assert.Equal((null, null, "EMRG"), Parse(line));
    }

    [Theory]
    [InlineData(" P25 TSBK Emergency Group Voice Channel Grant")]
    [InlineData("20:49:20 Sync: +P25p1 NAC/CC: 827; MPDU")]
    [InlineData("20:49:20 Sync: +P25p1 NAC/CC: 827; TDULC")]
    [InlineData("20:49:20 Sync: +P25p1 NAC/CC: 827; duid:EE")]
    [InlineData(" Call Termination; TGT: 100;")]
    [InlineData(" P25 Data Header CRC Error")]
    [InlineData(" Ignoring LDU2 not preceeded by LDU1")]
    [InlineData(" Decoding only P25 Phase 1 frames.")]
    [InlineData("20:49:20 Sync: +P25p1 NAC/CC: 827; HDU")]
    [InlineData(" HDU  ALG ID: 0x80 KEY ID: 0x0000 MI: 0x0000000000000000")]
    public void NonVoiceMetadata_DoesNotStartACall(string line) => Assert.Null(Parse(line));

    [Fact]
    public void TerminatorBursts_DoNotStartOrExtendCalls()
    {
        var decoder = new P25(NullLogger<P25>.Instance);
        int events = 0;
        decoder.OnActivity += (_, _, _) => events++;
        const string idle = "20:49:21 Sync: +P25p1 \u001b[36mNAC/CC: 827; \u001b[0m TDU";
        for (int i = 0; i < 504; i++) decoder.ParseLine(idle);
        Assert.Equal(0, events);

        decoder.ParseLine("20:49:22 Sync: +P25p1 NAC/CC: 827; LDU1");
        decoder.ParseLine("20:49:22 Sync: +P25p1 NAC/CC: 827; LDU2");
        decoder.ParseLine(idle);
        Assert.Equal(2, events);
    }

    [Fact]
    public void Emergency_Substring_Does_Not_Match()
    {
        // Whole-word match only.
        Assert.Null(Parse(" Emergencyish"));
    }
}
