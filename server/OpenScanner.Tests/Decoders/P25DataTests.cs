using Microsoft.Extensions.Time.Testing;
using OpenScanner.Server.Decoders;
using OpenScanner.Server.Models;
using OpenScanner.Server.Services;
using Xunit;

namespace OpenScanner.Tests;

public class P25DataTests
{
    private readonly List<RadioReport> _rows = [];
    private readonly FakeTimeProvider _time = new();
    private readonly P25DataParser _parser;
    private const string Sync = "12:00:00 Sync: +P25p1 NAC/CC: 827; ";
    private const string Fix = " MFID90 (Moto) GPS: Lat: 40.12345°N Lon: -70.12345°W (40.12345, -70.12345) Last Fix;";
    private const string Source = " Group Voice Channel User - Group 1 Source 12345";

    public P25DataTests() => _parser = new P25DataParser(new Channel(155, "Test", ""), _rows.Add, _time);

    private void Feed(params string[] lines)
    {
        foreach (var line in lines) _parser.Parse(line);
    }

    [Fact]
    public void VoiceCheckFailuresAreDiagnosticsWithoutUnverifiedIds()
    {
        Feed(Sync + "LDU1", Source, Sync + "LDU1", " LCW FEC ERR", " LCW FEC ERR",
            Sync + "LDU2", " LDU2 FEC ERR", Sync + "TDU");
        Assert.Equal(2, _rows.Count);
        Assert.All(_rows, r =>
        {
            Assert.Equal("Error", r.Kind);
            Assert.Equal("827", r.Nac);
            Assert.Null(r.UnitId);
        });
    }

    [Fact]
    public void EmbeddedGpsUsesRecentSourceInSameCallOnly()
    {
        Feed(Sync + "LDU1", Source, Sync + "LDU2", Sync + "LDU1", Fix);
        var fix = Assert.Single(_rows);
        Assert.Equal((12345, "827", "Last fix", 40.12345, -70.12345),
            (fix.UnitId, fix.Nac, fix.Detail, fix.Lat, fix.Lon));
        Feed(Sync + "TDU", Sync + "LDU1", Fix);
        Assert.Null(_rows.Last().UnitId);
        Feed(Source);
        _time.Advance(TimeSpan.FromSeconds(3));
        Feed(Sync + "LDU1", Fix.Replace("Last", "Current"));
        Assert.Null(_rows.Last().UnitId);
        Assert.Equal("Current fix", _rows.Last().Detail);
    }

    [Fact]
    public void RejectsMalformedAndProtectedPositions()
    {
        Feed(Sync + "LDU1", Fix.Replace("40.12345", "120.12345"), Fix + " Protected",
            Fix.Replace("40.12345, -70.12345", "0.0, 0.0"), "Sync: no sync", Fix);
        Assert.Empty(_rows);
    }

    [Fact]
    public void PreambleAndResponseKeepPacketDestinationSeparateFromTalker()
    {
        Feed(Sync + "LDU1", Source, Sync + "MPDU",
            " P25 Data - AN: 0; IO: 1; FMT: 15; SAP: 0x0F; Packet Data Scan Preamble;",
            " F: 1; Blocks: 00; Pad: 0; DST LLID: 67;",
            Sync + "MPDU", " P25 Data - AN: 0; IO: 1; FMT: 03; Response Packet: ACK (Success); C: 0;",
            " F: 1; Blocks: 00; SRC LLID: 86;", Sync + "MPDU", " P25 Data Header CRC Error");
        Assert.Equal(["Preamble", "Response", "Error"], _rows.Select(x => x.Kind).ToArray());
        Assert.Equal((67, "DST"), (_rows[0].UnitId, _rows[0].Direction));
        Assert.Equal((86, "SRC"), (_rows[1].UnitId, _rows[1].Direction));
        Assert.Null(_rows[2].UnitId);
        Assert.Equal("Packet header CRC failure", _rows[2].Detail);
    }

    [Fact]
    public void OnlyExplicitClearPacketTextIsAccepted()
    {
        Feed(Sync + "MPDU", " P25 Data - SAP: 0x01; Encrypted User Data;", " Text: hidden",
            Sync + "MPDU", " P25 Data - SAP: 0x04; Packet Data;", " Text: hello", " Text: duplicate");
        Assert.Equal("hello", Assert.Single(_rows).Detail);
    }
}
