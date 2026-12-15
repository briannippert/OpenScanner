using System.Globalization;
using System.Text.RegularExpressions;
using OpenScanner.Server.Models;
using OpenScanner.Server.Services;

namespace OpenScanner.Server.Decoders;

/// <summary>One decoder stream. A fix can follow a voice ID in a later LDU of the same call.</summary>
internal sealed class P25DataParser(Channel channel, Action<RadioReport> emit, TimeProvider clock)
{
    private static readonly Regex Sync = new(@"NAC/CC:\s*([0-9A-Fa-f]{3});\s*(\w+)");
    private static readonly Regex Source = new(@"Voice Channel User .*?Source (\d+)");
    private static readonly Regex Fix = new(@"GPS:.*?\((-?\d+\.\d+),\s*(-?\d+\.\d+)\)\s*(Current|Last) Fix;");
    private static readonly Regex Packet = new(@"(?:SAP: 0x[\dA-F]+;|Response Packet:)\s*([^;]+)");
    private static readonly Regex Address = new(@"(SRC|DST) LLID: (\d+)");
    private string? _nac, _frame, _header;
    private int? _source, _packetId;
    private string? _direction;
    private DateTimeOffset _sourceTime, _syncTime;
    private bool _textAllowed;

    private static int? Id(Match m, int index) =>
        m.Success && int.TryParse(m.Groups[index].Value, out int id) && id is > 0 and < 0xffffff ? id : null;

    internal void Parse(string line)
    {
        var now = clock.GetUtcNow();
        if (line.Contains("Sync:"))
        {
            var sync = Sync.Match(line);
            string? nac = sync.Success ? sync.Groups[1].Value.ToUpperInvariant() : null;
            _frame = sync.Success ? sync.Groups[2].Value : null;
            if (nac != _nac || _frame is not ("LDU1" or "LDU2")) _source = null;
            _nac = nac;
            _syncTime = now;
            _header = _direction = null;
            _packetId = null;
            _textAllowed = false;
            return;
        }
        if (_nac == null || now - _syncTime > TimeSpan.FromSeconds(2)) return;

        void Report(string kind, string detail, int? id = null, string? direction = null, double? lat = null, double? lon = null) =>
            emit(new RadioReport(now.UtcDateTime.ToString("O"), channel.Frequency, channel.AlphaTag ?? "",
                _nac, kind, detail, id, direction, lat, lon));

        if ((_frame == "LDU1" && line.Contains("LCW FEC ERR")) ||
            (_frame == "LDU2" && line.Contains("LDU2 FEC ERR")))
        {
            Report("Error", _frame == "LDU1" ? "Voice link control failed (LDU1)" : "Voice sync check failed (LDU2)");
            _frame = null;
            _source = null;
            return;
        }
        if (_frame == "LDU1")
        {
            if (line.Contains("Voice Channel User"))
            {
                _source = Id(Source.Match(line), 1);
                _sourceTime = now;
            }
            var fix = Fix.Match(line);
            if (!fix.Success || line.Contains("Protected")) return;
            if (!double.TryParse(fix.Groups[1].Value, CultureInfo.InvariantCulture, out double lat) ||
                !double.TryParse(fix.Groups[2].Value, CultureInfo.InvariantCulture, out double lon) ||
                Math.Abs(lat) > 90 || Math.Abs(lon) > 180 || (lat == 0 && lon == 0)) return;
            var src = now - _sourceTime < TimeSpan.FromSeconds(2) ? _source : null;
            Report("GPS", fix.Groups[3].Value + " fix", src, src.HasValue ? "SRC" : null, lat, lon);
            return;
        }
        if (_frame != "MPDU") return;
        if (line.Contains("CRC Error"))
        {
            Report("Error", line.Contains("Header CRC Error") ? "Packet header CRC failure" : "Packet CRC failure");
            _frame = null;
            return;
        }
        if (line.Contains("P25 Data -"))
        {
            var match = Packet.Match(line);
            if (match.Success) _header = match.Groups[1].Value.Trim();
            _textAllowed = line.Contains("SAP: 0x04;") || line.Contains("SAP: 0x00;");
        }
        if (_header != null && line.Contains("Blocks:"))
        {
            var addr = Address.Match(line);
            _packetId = Id(addr, 2);
            _direction = _packetId.HasValue ? addr.Groups[1].Value : null;
            string kind = _header.StartsWith("Packet Data Scan") ? "Preamble" :
                _header.StartsWith("Registration") ? "Registration" :
                _header.StartsWith("ACK") || _header.StartsWith("NACK") || _header.StartsWith("SACK") ? "Response" : "Data";
            Report(kind, _header, _packetId, _direction);
            _header = null;
        }
        if (_textAllowed && line.TrimStart().StartsWith("Text:", StringComparison.Ordinal))
        {
            var text = line[(line.IndexOf(':') + 1)..].Trim();
            if (text.Length > 0) Report("Text", text[..Math.Min(512, text.Length)], _packetId, _direction);
            _textAllowed = false;
        }
    }
}
