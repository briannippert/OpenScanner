using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;

namespace OpenScanner.Server.Services;

/// <summary>
/// Builds the Whisper prompt for one channel from the channel's own vocabulary:
/// <code>
/// &lt;alphaTag&gt; dispatch. &lt;Fire|Police&gt; radio. &lt;named radio aliases&gt;, &lt;top streets&gt;. Copy, received, 10-4. Adam, Boy, … Sam.
/// </code>
/// The aliases are the channel's named SRC aliases (not Dispatch or Everyone). The streets are
/// the 25 most often geocoded on the channel in the last 30 days, spelled out ("S BROADWAY" is
/// "South Broadway") the way they are spoken. Measured on the AI server (README, "Whisper
/// vocabulary"): street names correct went from 87/120 to 90/120 with no regressions, and the
/// prompt did not leak into transcripts of short clips.
///
/// Each channel's prompt is cached and rebuilt hourly, so a new street or alias shows up within
/// the hour without a database query per clip.
/// </summary>
public class ChannelPromptBuilder
{
    /// <summary>How many streets go in a prompt.</summary>
    public const int StreetCount = 25;

    /// <summary>How far back the street counts look.</summary>
    public static readonly TimeSpan Lookback = TimeSpan.FromDays(30);

    /// <summary>How long a built prompt is reused.</summary>
    public static readonly TimeSpan RebuildInterval = TimeSpan.FromHours(1);

    private const string Closing = "Copy, received, 10-4. Adam, Boy, Charles, David, Edward, Frank, Mary, Nora, Ocean, Paul, Robert, Sam.";

    private readonly IDatabase _db;
    private readonly ILogger? _logger;
    private readonly Func<DateTime> _utcNow;
    private readonly ConcurrentDictionary<string, (string Prompt, DateTime BuiltUtc)> _cache = new();

    public ChannelPromptBuilder(IDatabase db, ILogger? logger = null, Func<DateTime>? utcNow = null)
    {
        _db = db;
        _logger = logger;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    /// <summary>
    /// The prompt for a channel, from the cache when it is under an hour old. Null when the call
    /// has no channel name or the vocabulary could not be read, so the caller uses its default.
    /// </summary>
    public async Task<string?> GetPromptAsync(string? alphaTag, double frequency, string? description)
    {
        if (string.IsNullOrWhiteSpace(alphaTag)) return null;
        var key = $"{alphaTag}|{frequency.ToString("F4", CultureInfo.InvariantCulture)}";
        var now = _utcNow();
        if (_cache.TryGetValue(key, out var cached) && now - cached.BuiltUtc < RebuildInterval) return cached.Prompt;

        try
        {
            var aliases = await _db.GetAliasesAsync();
            var streets = await _db.GetChannelStreetsAsync(alphaTag, frequency,
                (now - Lookback).ToString("o", CultureInfo.InvariantCulture));
            var prompt = Build(alphaTag, IncidentAnalysisService.ServiceHint(alphaTag, description),
                UnitNames(aliases, alphaTag, frequency), TopStreets(streets, StreetCount));
            _cache[key] = (prompt, now);
            return prompt;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Could not build the Whisper prompt for a channel; using the last one built, or the default prompt");
            // A stale prompt is still better than the generic one.
            return cached.Prompt;
        }
    }

    /// <summary>
    /// The prompt text. <paramref name="service"/> is "fire" or "police"; anything else leaves
    /// out the service sentence rather than guess.
    /// </summary>
    internal static string Build(string alphaTag, string? service, IReadOnlyList<string> units, IReadOnlyList<string> streets)
    {
        var parts = new List<string> { $"{alphaTag.Trim()} dispatch." };
        if (service == "fire") parts.Add("Fire radio.");
        else if (service == "police") parts.Add("Police radio.");
        var terms = units.Concat(streets).ToList();
        if (terms.Count > 0) parts.Add(string.Join(", ", terms) + ".");
        parts.Add(Closing);
        return string.Join(" ", parts);
    }

    /// <summary>
    /// The channel's named SRC aliases: same alpha tag and frequency, containing a letter, not
    /// Dispatch or Everyone, each once, sorted.
    /// </summary>
    internal static IReadOnlyList<string> UnitNames(IEnumerable<RadioAlias> aliases, string alphaTag, double frequency) =>
        aliases
            .Where(a => string.Equals(a.Kind, "SRC", StringComparison.OrdinalIgnoreCase)
                        && a.AlphaTag == alphaTag && Math.Abs(a.Frequency - frequency) < 0.0005)
            .Select(a => a.Name?.Trim() ?? string.Empty)
            .Where(n => n.Any(char.IsLetter)
                        && !n.Equals("Dispatch", StringComparison.OrdinalIgnoreCase)
                        && !n.Equals("Everyone", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();

    // A numbered address from the geocoder: "16 SHEPARD AVE, SALEM, NH, 03079" -> "SHEPARD AVE".
    private static readonly Regex NumberedStreet = new(@"^\d+[A-Z]?\s+(.+?),", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>The street of a numbered matched address, or null when it has no house number.</summary>
    internal static string? StreetOf(string? matchedAddress)
    {
        if (string.IsNullOrWhiteSpace(matchedAddress)) return null;
        var m = NumberedStreet.Match(matchedAddress.Trim());
        return m.Success ? m.Groups[1].Value.Trim().ToUpperInvariant() : null;
    }

    /// <summary>
    /// The <paramref name="top"/> streets with the most calls, spelled out, most frequent first
    /// (ties alphabetical, so the prompt is stable from hour to hour).
    /// </summary>
    internal static IReadOnlyList<string> TopStreets(IEnumerable<AddressCount> addresses, int top)
    {
        var counts = new Dictionary<string, int>();
        foreach (var a in addresses)
        {
            var street = StreetOf(a.Address);
            if (street == null) continue;
            counts[street] = counts.GetValueOrDefault(street) + a.Count;
        }

        var result = new List<string>();
        foreach (var (street, _) in counts.OrderByDescending(c => c.Value).ThenBy(c => c.Key, StringComparer.Ordinal))
        {
            var spoken = Spoken(street);
            if (!result.Contains(spoken, StringComparer.OrdinalIgnoreCase)) result.Add(spoken);
            if (result.Count == top) break;
        }
        return result;
    }

    private static readonly Dictionary<string, string> Suffixes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["RD"] = "Road", ["ST"] = "Street", ["AVE"] = "Avenue", ["AV"] = "Avenue", ["DR"] = "Drive", ["LN"] = "Lane",
        ["CIR"] = "Circle", ["CT"] = "Court", ["PKWY"] = "Parkway", ["PL"] = "Place", ["TER"] = "Terrace", ["HWY"] = "Highway",
        ["BLVD"] = "Boulevard", ["WAY"] = "Way", ["SQ"] = "Square", ["TRL"] = "Trail", ["XING"] = "Crossing", ["PT"] = "Point",
        ["HL"] = "Hill", ["EXT"] = "Extension", ["ROW"] = "Row", ["RUN"] = "Run", ["LNDG"] = "Landing", ["VW"] = "View",
    };

    private static readonly Dictionary<string, string> Directions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["N"] = "North", ["S"] = "South", ["E"] = "East", ["W"] = "West",
    };

    /// <summary>
    /// A geocoder street as it is spoken: "S BROADWAY" is "South Broadway", "LOWELL RD" is
    /// "Lowell Road". A leading direction and a trailing road type are expanded only when the
    /// street has another word, so "N" or "ST" alone is left as a name.
    /// </summary>
    internal static string Spoken(string street)
    {
        var words = street.Replace(".", string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var output = new List<string>(words.Length);
        for (var i = 0; i < words.Length; i++)
        {
            var w = words[i];
            if (i == 0 && words.Length > 1 && Directions.TryGetValue(w, out var dir)) output.Add(dir);
            else if (i == words.Length - 1 && words.Length > 1 && Suffixes.TryGetValue(w, out var suffix)) output.Add(suffix);
            else output.Add(Capitalize(w));
        }
        return string.Join(" ", output);
    }

    private static string Capitalize(string word) =>
        word.Length == 0 ? word : char.ToUpperInvariant(word[0]) + word[1..].ToLowerInvariant();
}
