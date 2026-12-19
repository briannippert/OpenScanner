using OpenScanner.Server.Trunking;
using Xunit;

namespace OpenScanner.Tests.Trunking;

/// <summary>Lines as dsd-fme prints them. Those of the first two tests are from a recording of a real system.</summary>
public class P25TrunkParserTests
{
    private static readonly string[] Plans =
    [
        " Identifier Update UHF/VHF",
        "  Channel Identifier [2] BW [5] Transmit Offset [21E0]",
        "  Channel Spacing [032] Base Frequency [05F5E100] [500000000]",
        " Identifier Update for TDMA - Abbreviated",
        "  Channel Identifier [3] Channel Type [3] Transmit Offset [2960]",
        "  Channel Spacing [064] Base Frequency [09157562] [762006250] ",
        "  Channel Identifier [4] Channel Type [4] Transmit Offset [2960]",
        "  Channel Spacing [064] Base Frequency [09157562] [762006250] ",
    ];

    private static P25TrunkParser Ready()
    {
        var parser = new P25TrunkParser();
        foreach (var line in Plans) Assert.Empty(parser.Parse(line));
        return parser;
    }

    [Fact]
    public void ReadsARealCall()
    {
        var parser = Ready();
        Assert.Empty(parser.Parse(" Encrypted Group Voice Channel Grant"));
        Assert.Equal([new TrunkGrant(501_000_000, null, 20400, 4390041, true)],
            parser.Parse("  SVC [44] CHAN [20A0] Group [20400] Source [4390041]"));
        Assert.Equal([new TrunkGrant(501_000_000, null, 20400, null, null)],
            parser.Parse("  Channel 1 [20A0] Group 1 [20400][4FB0]"));
    }

    [Fact]
    public void LearnsTheSystemsIds()
    {
        var parser = Ready();
        Assert.False(parser.IsReceiving);
        parser.Parse("13:22:51 Sync: -P25p1  NAC/CC: 1A0; RFSS: 001; Site: 002;  TSBK");
        parser.Parse("  WACN [BEE00] SYSID [1AE] NAC [1A0]");
        Assert.Equal(("BEE00", "1AE", "1A0", true), (parser.Wacn, parser.SystemId, parser.Nac, parser.IsReceiving));
    }

    [Theory]
    [InlineData("  SVC [00] CHAN [3014] Group [5] Source [0]", 1)]
    [InlineData("  SVC [00] CHAN-T [3015] CHAN-R [3015] Group [5][0005]", 2)]
    public void TellsPhase2SlotsApart(string line, int slot)
    {
        // Two channel numbers to a 12.5 kHz carrier.
        Assert.Equal([new TrunkGrant(762_131_250, slot, 5, null, false)], Ready().Parse(line));
    }

    [Theory]
    [InlineData("  Channel 1 [20A0] Group 1 [5][0005]", 501_000_000, null)]
    [InlineData("  Channel 1 [B015] Group 1 [5][0005]", 762_131_250, 2)]
    public void ReadsTheChannelPlansOfNewerDsdFme(string line, long frequency, int? slot)
    {
        var parser = new P25TrunkParser();
        parser.Parse(" Iden: 2; Base Frequency: 500000000 Hz; Bandwidth: 12500 Hz; Spacing: 6250 Hz; TX Offset: +3000000 Hz; FDMA;");
        parser.Parse(" Iden: 11; Base Frequency: 762006250 Hz; Spacing: 12500 Hz; TX Offset: +30000000 Hz; TDMA;");
        Assert.Equal([new TrunkGrant(frequency, slot, 5, null, null)], parser.Parse(line));
    }

    [Fact]
    public void ReadsTwoPatchedCallsFromOneLine() =>
        Assert.Equal([new TrunkGrant(500_006_250, null, 7, null, null), new TrunkGrant(500_012_500, null, 8, null, null)],
            Ready().Parse("  CHAN1 [2001] SG [7][0007] CHAN2 [2002] SG [8][0008]"));

    [Theory]
    [InlineData("  Channel 1 [9001] Group 1 [5][0005]")]                // no channel plan yet
    [InlineData("  Channel 1 [4001] Group 1 [5][0005]")]                // four slots
    [InlineData("  Channel 1 [2001] Group 1 [0][0000]")]
    [InlineData("  DSO: 00; CHAN-T: 204C; CHAN-R: FFFF; Target: 1923712;")] // data
    [InlineData("  LRA [00] SYSID [1AE] RFSS ID [001] SITE ID [002] CHAN [20B4] SSC [70] ")]
    public void IgnoresWhatIsNotAVoiceCallItCanPlace(string line) => Assert.Empty(Ready().Parse(line));
}
