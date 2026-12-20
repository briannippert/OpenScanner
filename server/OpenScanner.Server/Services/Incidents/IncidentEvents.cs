using System.Text.RegularExpressions;

namespace OpenScanner.Server.Services;

/// <summary>
/// Compares what two calls at one address are about. Police and fire are often both sent to one
/// event (a cardiac arrest, a fight with injuries, a crash), but police channels have no medical
/// or fire call types, so the words of the calls are compared as well as their types.
/// </summary>
internal static class IncidentEvents
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.Compiled;

    private const string Medical = "medical", Crash = "crash", Fire = "fire", Violence = "violence";

    private static readonly (string Event, Regex Words)[] Words =
    [
        (Medical, new(@"\b(?:medical|medic|emd|sick|unconscious|unresponsive|breathing|chest pain|cardiac|cpr|overdose|seizure|stroke|" +
                      @"fall|fell|fallen|injur\w*|bleeding|cutting|suicid\w*|patient|mental|detox|scratched|bitten|lift assist)\b", Options)),
        (Crash, new(@"\b(?:accidents?|crash|collision|mva|mvc|rollover|airbags?|pedestrians?|into a (?:pole|tree|house|building))\b", Options)),
        (Fire, new(@"\b(?:smoke|burning|flames|explosion|transformer|wires?|on fire|(?:house|structure|brush|vehicle|working) fire|" +
                   @"gas|odor|alarms? (?:sounding|activation|going off))\b", Options)),
        (Violence, new(@"\b(?:domestic|assault\w*|fight\w*|disagreement|argument|stabb\w*|shot|shooting|attack\w*|weapon|knife)\b", Options)),
    ];

    // One service speaking of the other being at the scene or on the way.
    private static readonly Regex PoliceNamesFire = new(
        @"\b(?:(?:with|assist(?:ing)?|for) (?:the )?fire|fire (?:is|department|still|medical|requesting|en route|responding)|ambulance|rescue|ems)\b", Options);
    private static readonly Regex FireNamesPolice = new(@"\b(?:pd|police|officers?)\b", Options);

    private static string? OfType(string? callType) => callType switch
    {
        "medical" or "rescue" or "public_assistance" or "welfare_check" => Medical,
        "traffic_collision" => Crash,
        "fire" or "alarm" or "hazard" => Fire,
        "assault" or "domestic_disturbance" or "disturbance" => Violence,
        _ => null,
    };

    private static HashSet<string> Of(string? text, string? callType)
    {
        var found = Words.Where(w => w.Words.IsMatch(text ?? string.Empty)).Select(w => w.Event).ToHashSet();
        if (OfType(callType) is { } type) found.Add(type);
        return found;
    }

    /// <summary>
    /// Whether a police call and a fire call at the same place describe the same event. Being at
    /// one address is not enough: a traffic stop outside a building with a fire alarm is separate.
    /// </summary>
    public static bool PoliceAndFireMatch(string? policeText, string? policeType, string? fireText, string? fireType)
    {
        var police = Of(policeText, policeType);
        var fire = Of(fireText, fireType);
        if (police.Overlaps(fire)) return true;
        // People hurt in a fight or a crash: each service names its own side of it.
        if (fire.Contains(Medical) && (police.Contains(Violence) || police.Contains(Crash))) return true;
        if (police.Contains(Medical) && fire.Contains(Crash)) return true;
        return PoliceNamesFire.IsMatch(policeText ?? string.Empty) || FireNamesPolice.IsMatch(fireText ?? string.Empty);
    }

    /// <summary>Two calls of one service at one address: the same type, or one of them only "other".</summary>
    public static bool TypesCompatible(string? a, string? b) => a == b || a == "other" || b == "other";
}
