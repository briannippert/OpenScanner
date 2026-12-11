using System.Globalization;
using System.IO.Compression;

namespace OpenScanner.Server.Services.LocalStations;

/// <summary>Reads nearby fixed stations from the FCC ULS land-mobile public access archive.</summary>
public static class FccArchive
{
    public record Station(string CallSign, string Licensee, string City, string State, double Frequency, double Latitude, double Longitude, string[] Emissions, string? Mode, string ServiceCode = "");
    private record Site(string Id, string Number, string CallSign, string City, string State, double Lat, double Lon);

    /// <summary>Returns active license frequencies at fixed sites within the requested radius, in miles.</summary>
    public static List<Station> Find(Stream archive, double latitude, double longitude, double radiusMiles, CancellationToken cancellationToken = default)
    {
        using var zip = new ZipArchive(archive, ZipArchiveMode.Read, leaveOpen: true);
        IEnumerable<string[]> Rows(string name)
        {
            var entry = zip.GetEntry(name) ?? throw new InvalidDataException($"FCC archive is missing {name}.");
            using var reader = new StreamReader(entry.Open());
            while (reader.ReadLine() is { } line)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return line.Split('|');
            }
        }
        var sites = new Dictionary<(string, string), Site>();
        foreach (var f in Rows("LO.dat"))
        {
            if (f.Length < 27 || f[6] != "F" || !Coordinate(f, 19, out var lat) || !Coordinate(f, 23, out var lon)) continue;
            if (Distance(latitude, longitude, lat, lon) > radiusMiles) continue;
            sites[(f[1], f[8])] = new Site(f[1], f[8], f[4], f[12].Trim(), f[14].Trim(), lat, lon);
        }
        var ids = sites.Values.Select(s => s.Id).ToHashSet();
        var active = Rows("HD.dat").Where(f => f.Length > 5 && f[5] == "A" && ids.Contains(f[1]))
            .DistinctBy(f => f[1]).ToDictionary(f => f[1], f => f.Length > 6 ? f[6] : "");
        var names = new Dictionary<string, string>();
        foreach (var f in Rows("EN.dat"))
            if (f.Length > 7 && f[5] == "L" && active.ContainsKey(f[1])) names[f[1]] = f[7].Trim();
        var frequencies = new List<(Site Site, double Frequency)>();
        foreach (var f in Rows("FR.dat"))
        {
            if (f.Length <= 10 || !active.ContainsKey(f[1]) || !sites.TryGetValue((f[1], f[6]), out var site) ||
                !double.TryParse(f[10], NumberStyles.Float, CultureInfo.InvariantCulture, out var frequency) || frequency < 24 || frequency > 1766) continue;
            frequencies.Add((site, frequency));
        }
        var keys = frequencies.Select(f => (f.Site.Id, f.Site.Number, f.Frequency)).ToHashSet();
        var emissions = new Dictionary<(string, string, double), HashSet<string>>();
        foreach (var f in Rows("EM.dat"))
        {
            if (f.Length <= 9 || !active.ContainsKey(f[1]) || !double.TryParse(f[7], NumberStyles.Float, CultureInfo.InvariantCulture, out var frequency)) continue;
            var key = (f[1], f[5], frequency);
            if (!keys.Contains(key) || string.IsNullOrWhiteSpace(f[9])) continue;
            if (!emissions.TryGetValue(key, out var values)) emissions[key] = values = new(StringComparer.OrdinalIgnoreCase);
            values.Add(f[9].Trim().ToUpperInvariant());
        }
        return frequencies.DistinctBy(f => (f.Site.Id, f.Site.Number, f.Frequency)).Select(f => {
            var codes = emissions.GetValueOrDefault((f.Site.Id, f.Site.Number, f.Frequency))?.Order().ToArray() ?? [];
            return new Station(f.Site.CallSign, names.GetValueOrDefault(f.Site.Id, f.Site.CallSign), f.Site.City, f.Site.State, f.Frequency, f.Site.Lat, f.Site.Lon, codes, InferMode(codes), active[f.Site.Id]);
        }).OrderBy(s => Distance(latitude, longitude, s.Latitude, s.Longitude)).ToList();
    }

    internal static string[] SupportedModes(IEnumerable<string> emissions, bool requireVoice = false)
    {
        var modes = new HashSet<string>();
        foreach (var raw in emissions)
        {
            var code = raw.Trim().ToUpperInvariant();
            if (code.Length < 7 || (requireVoice && code[6] is not ('E' or 'W'))) continue;
            if (code.EndsWith("F3E") || code.EndsWith("G3E")) modes.Add("NFM");
            else if (code is "8K10F1E" or "8K10F1D" or "8K10F1W") modes.Add("P25");
            else if (code is "7K60FXE" or "7K60FXD" or "7K60F7E" or "7K60F7D" or "7K60F7W") modes.Add("DMR");
        }
        return modes.Order().ToArray();
    }

    internal static string? InferMode(IEnumerable<string> emissions)
    {
        var codes = emissions.ToArray();
        var modes = SupportedModes(codes);
        if (modes.Length != 1 || codes.Any(c => SupportedModes([c]).Length == 0)) return null;
        return modes[0];
    }

    private static bool Coordinate(string[] fields, int offset, out double value)
    {
        value = 0;
        if (!double.TryParse(fields[offset], NumberStyles.Float, CultureInfo.InvariantCulture, out var degrees) ||
            !double.TryParse(fields[offset + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out var minutes) ||
            !double.TryParse(fields[offset + 2], NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) ||
            fields[offset + 3] is not ("N" or "S" or "E" or "W")) return false;
        value = (degrees + minutes / 60 + seconds / 3600) * (fields[offset + 3] is "S" or "W" ? -1 : 1);
        return true;
    }

    private static double Distance(double lat1, double lon1, double lat2, double lon2)
    {
        var a = (lat2 - lat1) * Math.PI / 180;
        var b = (lon2 - lon1) * Math.PI / 180;
        var h = Math.Pow(Math.Sin(a / 2), 2) + Math.Cos(lat1 * Math.PI / 180) * Math.Cos(lat2 * Math.PI / 180) * Math.Pow(Math.Sin(b / 2), 2);
        return 3958.8 * 2 * Math.Asin(Math.Min(1, Math.Sqrt(h)));
    }
}
