using OpenScanner.Server.Decoders;
using OpenScanner.Server.Models;
using OpenScanner.Server.Services;
using Xunit;

namespace OpenScanner.Tests;

public class DmrDataTests
{
    private const string Sync = "12:34:56 Sync: +DMR [slot1] slot2 | Color Code=01 | DATA";
    private const string Header = " Slot 1 Data Header - Indiv - Confirmed Delivery - Source: 1234 Target: 999 ";
    private const string Fix = " Lat: 40.12345 Lon: -71.54321 (40.12345, -71.54321)";
    private readonly List<RadioReport> _rows = [];
    private readonly DmrDataParser _parser;

    public DmrDataTests() => _parser = new(new Channel { Frequency = 450, DmrSlot = 1, DmrColorCode = 1 },
        _rows.Add, TimeProvider.System);

    [Fact]
    public void HeaderAndCompletedUdpPacketUseTheirOwnAddresses()
    {
        _parser.Parse(Sync, 1, 1);
        _parser.Parse(Header, 1, null);
        _parser.Parse(Sync, 1, 1);
        _parser.Parse(" SRC(24): 00004567; IP: 010.000.017.215;", 0, null);
        _parser.Parse(" UDP Protocol; Datagram Len: 42; UDP Checksum: 1234; LRRP;", 0, null);
        _parser.Parse(Fix, 0, null);
        _parser.Parse(Fix, 0, null);
        Assert.Collection(_rows,
            r => { Assert.Equal("Data", r.Kind); Assert.Equal(1234, r.UnitId); Assert.Contains("999", r.Detail); },
            r => {
                Assert.Equal("GPS", r.Kind);
                Assert.Equal("DMR", r.Protocol);
                Assert.Equal(4567, r.UnitId);
                Assert.Equal(40.12345, r.Lat);
                Assert.Equal(-71.54321, r.Lon);
                Assert.Equal(1, r.Slot);
                Assert.Equal(1, r.ColorCode);
            });
    }

    [Fact]
    public void RejectsWrongSlotColorBadFixAndStaleSource()
    {
        _parser.Parse(Sync, 2, 1);
        _parser.Parse(Header, 1, null);
        _parser.Parse(Sync, 1, 2);
        _parser.Parse(Header, 1, null);
        _parser.Parse(Sync, 1, 1);
        _parser.Parse(" SRC(MNIS): 00002345;", 0, null);
        _parser.Parse(" DST(MNIS): 00000001; MNIS LRRP;", 0, null);
        _parser.Parse(Sync, 1, 1);
        _parser.Parse(Fix, 0, null);
        _parser.Parse(" NMEA / LOCN; Source: 2345; (100.00000°, -71.00000°);", 0, null);
        _parser.Parse(" NMEA / LOCN; Source: 2345; (40.00000°, -71.00000°);", 0, null);
        Assert.Equal(2345, Assert.Single(_rows).UnitId);
    }

    [Fact]
    public void ApplicationsRespectPacketBoundaries()
    {
        _parser.Parse(Sync, 1, 1);
        _parser.Parse(" SRC(24): 00001234; IP: 010.000.004.210;", 0, null);
        _parser.Parse(" UDP Protocol; Datagram Len: 52; UDP Checksum: 0000; TMS Len: 14;", 0, null);
        _parser.Parse(" Text: Test message", 0, null);
        _parser.Parse(" Text: Unrelated", 0, null);
        _parser.Parse(Sync, 1, 1);
        _parser.Parse(" SRC(MNIS): 00002345;", 0, null);
        _parser.Parse(" DST(MNIS): 00000001; MNIS LRRP;", 0, null);
        _parser.Parse(Fix, 0, null);
        Assert.Collection(_rows,
            r => { Assert.Equal("Text", r.Kind); Assert.Equal("Test message", r.Detail); },
            r => { Assert.Equal("GPS", r.Kind); Assert.Equal(2345, r.UnitId); });
    }
}
