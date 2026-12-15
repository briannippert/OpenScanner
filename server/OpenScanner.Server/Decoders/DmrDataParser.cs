using System.Globalization;
using System.Text.RegularExpressions;
using OpenScanner.Server.Models;
using OpenScanner.Server.Services;

namespace OpenScanner.Server.Decoders;

/// <summary>Read DSD-FME dmr_block.c and dmr_pdu.c output. A completed PDU prints
/// its own addresses and location together, even when its blocks spanned many bursts.</summary>
internal sealed class DmrDataParser(Channel channel, Action<RadioReport> emit, TimeProvider clock)
{
    private static readonly Regex Header = new(@"Slot ([12]) Data Header - (Group|Indiv) - (.{1,80}?) - Source: (\d+) Target: (\d+)");
    private static readonly Regex Source = new(@"^\s*SRC\((?:24|MNIS)\): (\d+);");
    private static readonly Regex Destination = new(@"^\s*DST\((?:24|MNIS)\): (\d+);");
    private static readonly Regex Locn = new(@"^\s*NMEA / LOCN; Source: (\d+);");
    private static readonly Regex Coordinates = new(@"\((-?\d+\.\d+)°?,\s*(-?\d+\.\d+)°?\)");
    private DateTimeOffset _sync;
    private int _slot;
    private int? _cc, _source, _destination;
    private bool _lrrp, _text;

    private static int? Id(string value) =>
        int.TryParse(value, out var id) && id is > 0 and < 0xffffff ? id : null;

    internal void Parse(string line, int slot, int? colorCode)
    {
        var now = clock.GetUtcNow();
        if (line.Contains("Sync:"))
        {
            _slot = slot;
            _cc = colorCode;
            _sync = now;
            _source = _destination = null;
            _text = _lrrp = false;
        }
        if (_slot == 0 || now - _sync > TimeSpan.FromSeconds(2) ||
            channel.DmrSlot is int ts && ts != _slot ||
            channel.DmrColorCode is int cc && cc != _cc) return;
        if (line.Contains("CRC ERR") || line.Contains("FEC ERR") || line.Contains("Encrypted PDU"))
        {
            _slot = 0;
            return;
        }

        void Report(string kind, string detail, int? source, double? lat = null, double? lon = null) =>
            emit(new RadioReport(now.UtcDateTime.ToString("O"), channel.Frequency, channel.AlphaTag ?? "",
                "", kind, detail, source, source.HasValue ? "SRC" : null, lat, lon, "DMR", _cc, _slot));

        var header = Header.Match(line);
        if (header.Success)
        {
            var h = header.Groups;
            if (h[1].Value != _slot.ToString() || !int.TryParse(h[5].Value, out var target) ||
                channel.DmrTalkgroup is int tg && target != tg) return;
            Report(h[3].Value.StartsWith("Response Packet") ? "Response" : "Data",
                $"{h[3].Value} · {h[2].Value} target {target}", Id(h[4].Value));
            return;
        }

        if (line.Contains("Multi Block PDU Message CRC32 ERR"))
        {
            if (channel.DmrTalkgroup == null) Report("Error", "Packet CRC32 failed", null);
            _slot = 0;
            return;
        }

        var src = Source.Match(line);
        if (src.Success)
        {
            _source = Id(src.Groups[1].Value);
            _destination = null;
            _text = _lrrp = false;
        }
        var dst = Destination.Match(line);
        if (dst.Success) _destination = Id(dst.Groups[1].Value);
        if (channel.DmrTalkgroup is int filter && filter != _destination) return;

        // DSD-FME prints the application on the UDP or MNIS destination line.
        if (_source.HasValue && (line.TrimStart().StartsWith("UDP Protocol;") || dst.Success))
        {
            _lrrp = line.Contains("LRRP;");
            _text = line.Contains("TMS Len:");
            if (line.Contains("ARS;")) Report("Registration", "ARS packet", _source);
            if (_text && line.Contains("Acknowledgment;"))
            {
                Report("Response", "TMS acknowledgement", _source);
                _text = false;
            }
            return;
        }
        if (_text && line.TrimStart().StartsWith("Text:"))
        {
            _text = false;
            var message = line.TrimStart()[5..].Trim();
            if (message.Length > 0) Report("Text", message[..Math.Min(message.Length, 1024)], _source);
            return;
        }

        var locn = Locn.Match(line);
        if (!locn.Success && !(_lrrp && line.TrimStart().StartsWith("Lat:"))) return;
        _lrrp = false;
        var unit = locn.Success ? Id(locn.Groups[1].Value) : _source;
        if (unit == null) return;
        var fix = Coordinates.Match(line);
        if (!fix.Success ||
            !double.TryParse(fix.Groups[1].Value, CultureInfo.InvariantCulture, out var lat) ||
            !double.TryParse(fix.Groups[2].Value, CultureInfo.InvariantCulture, out var lon) ||
            Math.Abs(lat) > 90 || Math.Abs(lon) > 180 || (lat == 0 && lon == 0)) return;
        Report("GPS", locn.Success ? "NMEA / LOCN" : "LRRP", unit, lat, lon);
    }
}
