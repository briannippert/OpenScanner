using System.Text.RegularExpressions;
using OpenScanner.Server.Models;

namespace OpenScanner.Server.Services;

/// <summary>
/// Field-unit radios for <c>/v2/transmission</c> follow-up detection. On a repeated or trunked
/// channel <see cref="CallLog.SourceID"/> is usually the dispatch console that keyed last; the
/// unit itself is in <see cref="CallLog.SpeakerChain"/> ("864262 → 1"). A unit stays on one
/// incident until it clears, so the calls its radio was heard in are the best history for its
/// next call, even when other traffic has pushed them out of the last few minutes.
/// </summary>
public static class UnitRadios
{
    /// <summary>How far back a unit's own calls are sent as history.</summary>
    public static readonly TimeSpan UnitWindow = TimeSpan.FromMinutes(60);

    /// <summary>How much channel traffic decides which radios are consoles.</summary>
    public static readonly TimeSpan ConsoleWindow = TimeSpan.FromHours(24);

    /// <summary>At most this many history slots go to the unit's own calls before recent traffic.</summary>
    public const int UnitSlots = 6;

    // Fewer distinct radios than this is too little traffic to tell consoles from units.
    private const int MinRadiosForStats = 4;

    private static readonly Regex ConsoleAlias = new(
        @"\b(dispatch(er)?|console|fire\s*alarm|communications|comm\s*center|ecc|repeater)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>The radios heard in a call: the speaker chain in key-up order, then the source if not in it.</summary>
    public static IReadOnlyList<int> Heard(string? speakerChain, int? sourceId)
    {
        var ids = string.IsNullOrWhiteSpace(speakerChain)
            ? new List<int>()
            : Regex.Split(speakerChain, @"\s*(?:→|->|>|,)\s*")
                .Select(p => int.TryParse(p.Trim(), out var id) ? (int?)id : null)
                .OfType<int>().ToList();
        if (sourceId is { } source && !ids.Contains(source)) ids.Add(source);
        return ids;
    }

    /// <summary>What is known about a channel's radios: which are consoles, and whether there was enough traffic to tell.</summary>
    public sealed record ChannelRadios(IReadOnlySet<int> Consoles, bool Decided)
    {
        public static readonly ChannelRadios Unknown = new(new HashSet<int>(), false);

        /// <summary>
        /// true for a console, false for a unit, null when unknown. An alias decides first
        /// ("Dispatch" is a console, "Engine 1" a unit), then the channel's traffic.
        /// </summary>
        public bool? IsConsole(int id, string? alias) =>
            !string.IsNullOrWhiteSpace(alias) ? ConsoleAlias.IsMatch(alias)
            : Consoles.Contains(id) ? true
            : Decided ? false : null;
    }

    /// <summary>
    /// Consoles from a channel's traffic: a console answers everyone, so it is heard alongside
    /// at least 45% of the channel's distinct radios, while a unit mostly talks to dispatch.
    /// (Measured on a month of real traffic, this separates them cleanly on every channel.)
    /// </summary>
    public static ChannelRadios Classify(IEnumerable<(string? SpeakerChain, int? SourceId)> calls)
    {
        var partners = new Dictionary<int, HashSet<int>>();
        foreach (var (chain, source) in calls)
        {
            var ids = Heard(chain, source);
            foreach (var id in ids)
            {
                if (!partners.TryGetValue(id, out var set)) partners[id] = set = new HashSet<int>();
                set.UnionWith(ids.Where(other => other != id));
            }
        }
        if (partners.Count < MinRadiosForStats) return ChannelRadios.Unknown;
        var consoles = partners.Where(p => p.Value.Count >= 0.45 * partners.Count).Select(p => p.Key).ToHashSet();
        return new ChannelRadios(consoles, true);
    }

    /// <summary>The field-unit radios of a call: everything heard that is not known to be a console.</summary>
    public static HashSet<int> Units(string? speakerChain, int? sourceId, ChannelRadios radios, Func<int, string?> alias) =>
        Heard(speakerChain, sourceId).Where(id => radios.IsConsole(id, alias(id)) != true).ToHashSet();

    /// <summary>
    /// Picks the history for a call from <paramref name="rows"/> (the channel's calls in the
    /// last <see cref="UnitWindow"/>, any order): first up to <see cref="UnitSlots"/> of the newest
    /// calls in which a unit of the current call was heard, then the newest calls within
    /// <paramref name="recentWindow"/>, then more of the unit's calls, at most <paramref name="max"/>
    /// in all. Returns them oldest first, each marked when it shares a unit.
    /// </summary>
    public static IReadOnlyList<(ChannelHistoryCall Row, bool SharesUnit)> SelectHistory(
        IReadOnlySet<int> currentUnits, IEnumerable<ChannelHistoryCall> rows, ChannelRadios radios,
        Func<int, string?> alias, DateTime now, TimeSpan recentWindow, int max)
    {
        var newest = rows.Where(r => !string.IsNullOrWhiteSpace(r.Transcription))
            .OrderByDescending(r => r.Timestamp, StringComparer.Ordinal).ToList();
        var shared = currentUnits.Count == 0 ? new List<ChannelHistoryCall>()
            : newest.Where(r => Units(r.SpeakerChain, r.SourceID, radios, alias).Overlaps(currentUnits)).ToList();
        var recent = newest.Where(r => Parse(r.Timestamp) is { } t && now - t <= recentWindow).ToList();

        var picked = new List<ChannelHistoryCall>();
        void Add(IEnumerable<ChannelHistoryCall> source, int limit)
        {
            foreach (var row in source)
            {
                if (picked.Count >= limit) return;
                if (!picked.Contains(row)) picked.Add(row);
            }
        }
        Add(shared, Math.Min(UnitSlots, max));
        Add(recent, max);
        Add(shared, max);
        var sharedSet = shared.ToHashSet();
        return picked.OrderBy(r => r.Timestamp, StringComparer.Ordinal).Select(r => (r, sharedSet.Contains(r))).ToList();
    }

    private static DateTime? Parse(string? value) =>
        DateTime.TryParse(value, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var utc)
            ? utc : null;
}
