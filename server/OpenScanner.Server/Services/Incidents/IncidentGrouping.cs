using System.Globalization;
using System.Text.RegularExpressions;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;

namespace OpenScanner.Server.Services;

/// <summary>
/// Decides which incident a call belongs to when the AI server did not link it to an earlier
/// call, so several transmissions about one incident (dispatch, en route, on scene) are grouped.
/// A call joins an earlier one when they are
/// <list type="bullet">
/// <item>from the same service, within <see cref="RadiusMeters"/> and <see cref="Window"/>;</item>
/// <item>from the same service, at the same address with a compatible call type, within
/// <see cref="AddressWindow"/>, or <see cref="Window"/> when they are on different channels and
/// one of them could not be located;</item>
/// <item>police and fire, within <see cref="RadiusMeters"/> (or at the same address, when one could
/// not be located) and <see cref="Window"/>, and about the same event (see
/// <see cref="IncidentEvents"/>).</item>
/// </list>
/// Before any of these, and before the AI server's link, a call naming its command joins the incident
/// on that street (see <see cref="CommandIncidentAsync"/>).
/// Matching any call in a group lets a long incident chain along. eval/grouping_rules.py in the AI
/// server's repository mirrors these rules to measure them.
/// </summary>
public static class IncidentGrouping
{
    /// <summary>How far apart two geocoded points can be and still be the same incident.</summary>
    public const double RadiusMeters = 100;

    /// <summary>How far apart in time two nearby calls can be and still be the same incident.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    /// <summary>The same for two calls of one service at the same address.</summary>
    public static readonly TimeSpan AddressWindow = TimeSpan.FromMinutes(60);

    // Half-width of the SQL pre-filter box in degrees of latitude (~111 m), just over the radius.
    private const double BoxDegrees = 0.001;

    /// <summary>Great-circle distance in metres.</summary>
    public static double DistanceMeters(double lat1, double lon1, double lat2, double lon2)
    {
        const double R = 6_371_000;
        static double Rad(double d) => d * Math.PI / 180.0;
        var dLat = Rad(lat2 - lat1);
        var dLon = Rad(lon2 - lon1);
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
              + Math.Cos(Rad(lat1)) * Math.Cos(Rad(lat2)) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * R * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
    }

    /// <summary>
    /// "16 Shepherd Avenue, Salem, NH" and "16 SHEPHERD AVE" both as "16 shepherd ave", or null for
    /// text without a house number and street.
    /// </summary>
    internal static string? AddressKey(string? address)
    {
        if (string.IsNullOrWhiteSpace(address)) return null;
        var words = Words(address.Split(',')[0]);
        return words.Length < 2 || !words[0].All(char.IsAsciiDigit) ? null : string.Join(' ', words);
    }

    /// <summary>Lowercase words, with street types and directions abbreviated.</summary>
    private static string[] Words(string text) => Regex.Matches(text.ToLowerInvariant().Replace("'", ""), "[a-z0-9]+")
        .Select(m => Abbreviations.GetValueOrDefault(m.Value, m.Value)).ToArray();

    private static readonly Dictionary<string, string> Abbreviations = new()
    {
        ["street"] = "st", ["road"] = "rd", ["avenue"] = "ave", ["drive"] = "dr", ["lane"] = "ln", ["court"] = "ct",
        ["circle"] = "cir", ["boulevard"] = "blvd", ["place"] = "pl", ["terrace"] = "ter",
        ["north"] = "n", ["south"] = "s", ["east"] = "e", ["west"] = "w",
    };

    private static string? AddressKey(string? matched, string? spoken) => AddressKey(matched) ?? AddressKey(spoken);

    /// <summary>
    /// Whether an address key names a street, so that it says where a call is on any channel.
    /// "93 South" is the highway: two calls there can be miles apart.
    /// </summary>
    internal static bool NamesStreet(string key) => key.Split(' ').Skip(1).Any(w => w is not ("n" or "s" or "e" or "w" or "northbound" or "southbound" or "eastbound" or "westbound"));

    /// <summary>
    /// Whether a call names the command on an address's street: "Fire alarm to Henry Street Command"
    /// for "11 Henry Street". Units stop giving the house number once command is established.
    /// </summary>
    internal static bool NamesCommand(string? transcription, string? address)
    {
        if (string.IsNullOrWhiteSpace(transcription) || string.IsNullOrWhiteSpace(address)) return false;
        var street = Words(address.Split(',')[0]).SkipWhile(w => char.IsAsciiDigit(w[0])).ToArray();
        // One word is too little: "Newington Command" is the town's, not Newington Road's.
        if (street.Length < 2) return false;
        var said = Words(transcription);
        for (var i = 0; i + street.Length < said.Length; i++)
        {
            if (said[i + street.Length] != "command" || !said.AsSpan(i, street.Length).SequenceEqual(street)) continue;
            // "North Main Street Command" is not on Main Street.
            if (i == 0 || said[i - 1] is not ("n" or "s" or "e" or "w")) return true;
        }
        return false;
    }

    /// <summary>
    /// The incident whose command a call names, or null: the latest one on that street, on the same
    /// channel, within <see cref="AddressWindow"/> before the call. Call types are not compared, since
    /// command traffic ("we're at the 20-minute mark") rarely says what the incident is.
    /// </summary>
    public static async Task<string?> CommandIncidentAsync(IDatabase db, GroupingCall call)
    {
        if (call.Transcription?.Contains("command", StringComparison.OrdinalIgnoreCase) != true
            || !TryParseUtc(call.Timestamp, out var when)) return null;
        var candidates = (await db.FindIncidentCandidatesAsync(
            null, null, BoxDegrees,
            (when - AddressWindow).ToString("o", CultureInfo.InvariantCulture),
            when.ToString("o", CultureInfo.InvariantCulture),
            call.TransmissionId)).ToList();
        var match = candidates
            .Where(c => c.AlphaTag == call.AlphaTag && !string.IsNullOrEmpty(c.IncidentId)
                && (NamesCommand(call.Transcription, c.MatchedAddress) || NamesCommand(call.Transcription, c.Address))
                && !GivesOtherNumber(call, c))
            .MaxBy(c => TryParseUtc(c.Timestamp, out var t) ? t : DateTime.MinValue);
        return match is null ? null : await JoinAsync(db, candidates, match.IncidentId);
    }

    // "On scene, 134 North Broadway, I'll have North Broadway Command" is not the call at 159.
    private static bool GivesOtherNumber(GroupingCall call, IncidentCandidate c)
    {
        var mine = AddressKey(call.Address)?.Split(' ', 2);
        var theirs = AddressKey(c.MatchedAddress, c.Address)?.Split(' ', 2);
        return mine is not null && theirs is not null && mine[1] == theirs[1] && mine[0] != theirs[0]
            && Words(call.Transcription!).Contains(mine[0]);
    }

    /// <summary>
    /// The incident id of the matching candidate that is closest in time to <paramref name="when"/>,
    /// or null when none matches.
    /// </summary>
    public static string? Pick(IEnumerable<IncidentCandidate> candidates, GroupingCall call, DateTime when)
    {
        string? best = null;
        var bestGap = TimeSpan.MaxValue;
        foreach (var c in candidates)
        {
            if (string.IsNullOrEmpty(c.IncidentId) || !TryParseUtc(c.Timestamp, out var t)) continue;
            var gap = (t - when).Duration();
            if (gap >= bestGap || !Matches(c, call, gap)) continue;
            best = c.IncidentId;
            bestGap = gap;
        }
        return best;
    }

    private static bool Matches(IncidentCandidate c, GroupingCall call, TimeSpan gap)
    {
        // Null when either call has no coordinates.
        bool? near = call.Lat is { } lat && call.Lon is { } lon && c.Lat is { } cLat && c.Lon is { } cLon
            ? DistanceMeters(lat, lon, cLat, cLon) <= RadiusMeters
            : null;
        var key = AddressKey(call.MatchedAddress, call.Address);
        var sameAddress = key is not null && key == AddressKey(c.MatchedAddress, c.Address);
        // Several towns have a Main Street, so coordinates decide when both calls have them. Without,
        // one house number and street said on two channels within minutes is one place: agencies
        // are sent to the same call together. The town is not compared, as it is often misheard.
        var sameSoon = gap <= Window && (near ?? (sameAddress && NamesStreet(key!)));
        if (c.Service == call.Service)
        {
            if (near == true && gap <= Window) return true;
            return gap <= AddressWindow && sameAddress && IncidentEvents.TypesCompatible(call.CallType, c.CallType) &&
                (near ?? (c.AlphaTag == call.AlphaTag || sameSoon));
        }
        if (!sameSoon) return false;
        return (call.Service, c.Service) switch
        {
            ("police", "fire") => IncidentEvents.PoliceAndFireMatch(call.Transcription, call.CallType, c.Transcription, c.CallType),
            ("fire", "police") => IncidentEvents.PoliceAndFireMatch(c.Transcription, c.CallType, call.Transcription, call.CallType),
            _ => false,
        };
    }

    /// <summary>
    /// The incident id for a call: a matching incident's id, or the call's own transmission id
    /// when it has a location and starts a new incident. Null for a call without a location that
    /// matches nothing; it gets an incident when a later call continues it, or here when a later
    /// call is at the same address.
    /// </summary>
    public static async Task<string?> ResolveAsync(IDatabase db, GroupingCall call)
    {
        var start = call.Lat is not null && call.Lon is not null ? call.TransmissionId : null;
        if (!TryParseUtc(call.Timestamp, out var when)) return start;
        if (start is null && AddressKey(call.Address) is null) return null;
        var candidates = (await db.FindIncidentCandidatesAsync(
            call.Lat, call.Lon, BoxDegrees,
            (when - AddressWindow).ToString("o", CultureInfo.InvariantCulture),
            (when + AddressWindow).ToString("o", CultureInfo.InvariantCulture),
            call.TransmissionId)).ToList();
        return Pick(candidates, call, when) is { } joined ? await JoinAsync(db, candidates, joined) : start;
    }

    private static async Task<string> JoinAsync(IDatabase db, IEnumerable<IncidentCandidate> candidates, string joined)
    {
        // The matched call may have been left without an incident, having no location: it starts this one.
        if (candidates.Any(c => c.TransmissionId == joined)) await db.SetIncidentIdAsync(joined, joined);
        return joined;
    }

    private static bool TryParseUtc(string? value, out DateTime utc)
    {
        if (DateTime.TryParse(value, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out utc))
        {
            return true;
        }
        utc = default;
        return false;
    }
}

/// <summary>What <see cref="IncidentGrouping"/> needs to know about the call being grouped.</summary>
public sealed record GroupingCall(string TransmissionId, string Timestamp, string? AlphaTag, string? Transcription,
    string? Service, string? CallType, string? Address, string? MatchedAddress, double? Lat, double? Lon);
