using System.Net;
using System.Text.RegularExpressions;

namespace OpenScanner.Server.Services;

/// <summary>
/// Removes private details from log lines before they go into a support package, which people
/// attach to public issues.
/// </summary>
public partial class SupportLogScrubber
{
    private readonly List<(string Value, string Replacement)> _known = new();

    /// <param name="privateValues">Saved settings to remove wherever they appear. For a URL, its host is removed too.</param>
    /// <param name="homeDir">The user's home folder, replaced with <c>~</c> because it contains their username.</param>
    public SupportLogScrubber(IEnumerable<string?> privateValues, string? homeDir = null)
    {
        foreach (var raw in privateValues)
        {
            var value = raw?.Trim();
            if (string.IsNullOrEmpty(value)) continue;
            _known.Add((value, "[removed]"));
            if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Host.Length > 0) _known.Add((uri.Host, "[host]"));
        }
        if (homeDir is { Length: > 1 }) _known.Add((homeDir.TrimEnd('/'), "~"));
        // Longest first, so a value that contains another is removed whole.
        _known.Sort((a, b) => b.Value.Length.CompareTo(a.Value.Length));
    }

    /// <summary>Returns the log entry without private details.</summary>
    public string Scrub(string entry)
    {
        // An error reply can quote the request, which holds transcripts and addresses.
        entry = HttpErrorBody().Replace(entry, "$1[removed]");
        entry = Url().Replace(entry, "[url]");
        entry = SerialNumber().Replace(entry, "$1[serial]");
        foreach (var (value, replacement) in _known)
        {
            // Whole words only: a short topic such as "fire" must not eat into other words.
            entry = Regex.Replace(entry, $@"(?<!\w){Regex.Escape(value)}(?!\w)", replacement.Replace("$", "$$"), RegexOptions.IgnoreCase);
        }
        entry = IPv4().Replace(entry, "[ip]");
        return IPv6Candidate().Replace(entry, m => IsIPv6(m.Value) ? "[ip]" : m.Value);
    }

    // Times such as 12:30:05 have the same characters but don't parse as an address.
    private static bool IsIPv6(string s) => s.Count(c => c == ':') >= 2 && IPAddress.TryParse(s, out _);

    [GeneratedRegex(@"(\bHTTP \d{3}\)?: ).*", RegexOptions.Singleline)]
    private static partial Regex HttpErrorBody();

    [GeneratedRegex(@"\b(?:https?|wss?)://[^\s'""<>)]+", RegexOptions.IgnoreCase)]
    private static partial Regex Url();

    // "sn:00000001" in SDR IDs and "SN: 00000001" in librtlsdr's device list.
    [GeneratedRegex(@"(\bsn:\s*)[^\s,;()]+", RegexOptions.IgnoreCase)]
    private static partial Regex SerialNumber();

    [GeneratedRegex(@"(?<![\w.])(?:\d{1,3}\.){3}\d{1,3}(?![\w.]*\d)")]
    private static partial Regex IPv4();

    [GeneratedRegex(@"(?<![\w:])[0-9a-f]*:[0-9a-f:]*:[0-9a-f]*(?![\w:])", RegexOptions.IgnoreCase)]
    private static partial Regex IPv6Candidate();
}
