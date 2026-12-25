using OpenScanner.Server.Models;

namespace OpenScanner.Server.Services;

/// <summary>
/// Follows fire and EMS units from call to call. A unit stays on the incident it was sent to until
/// it is available, at the hospital or sent elsewhere, so "Rescue 2, you're available" belongs to
/// the incident Rescue 2 is on even though the call names no address, and an incident whose units
/// have all left is over. The statuses come from the AI server's <c>/v2/unit-status</c>.
/// </summary>
public static class UnitBoard
{
    /// <summary>A unit not heard from for this long is no longer assumed to be on its incident.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromHours(2);

    // "You're responding to..." this long after the unit was assigned is a new run, not the same one.
    private static readonly TimeSpan SameRun = TimeSpan.FromMinutes(5);

    private static readonly HashSet<string> Responding = ["dispatched", "en_route"];
    private static readonly HashSet<string> Working = ["dispatched", "en_route", "on_scene"];
    private static readonly HashSet<string> Left = ["available", "at_hospital"];

    /// <summary>The incident the units heard in a call are on, or null when there is none or more than one.</summary>
    public static string? IncidentOf(IReadOnlyList<UnitStatus> heard, string? speaker, IReadOnlyList<UnitStatusRow> board, DateTime when)
    {
        var named = heard.Where(s => s.Unit is not null).ToList();
        var units = named.Count > 0 ? named.Select(s => s.Unit!) : speaker is null ? [] : new[] { speaker };
        var on = board.Where(b => b.IncidentId is not null && b.Status != "available" && units.Contains(b.Unit, StringComparer.OrdinalIgnoreCase)).ToList();
        if (on.Select(b => b.IncidentId).Distinct().Count() != 1) return null;
        var newRun = named.Any(s => s.Status == "dispatched" || (s.Status == "en_route"
            && on.Any(b => Same(b.Unit, s.Unit) && when - b.AssignedAt > SameRun)));
        return newRun ? null : on[0].IncidentId;
    }

    /// <summary>
    /// The board rows a call adds. <paramref name="onIncident"/> are the units already on
    /// <paramref name="incidentId"/>: "all companies available" is about those still working there.
    /// A unit sent to another incident has left its old one.
    /// </summary>
    public static IReadOnlyList<UnitStatusRow> Changes(string? incidentId, IReadOnlyList<UnitStatus> heard,
        IReadOnlyList<UnitStatusRow> board, IReadOnlyList<UnitStatusRow> onIncident)
    {
        var rows = new List<UnitStatusRow>();
        foreach (var said in heard)
        {
            if (said.Unit is null)
            {
                rows.AddRange(onIncident.Where(u => Working.Contains(u.Status) && !heard.Any(h => Same(h.Unit, u.Unit)))
                    .Select(u => new UnitStatusRow { Unit = u.Unit, Status = said.Status, IncidentId = incidentId }));
                continue;
            }
            var before = board.FirstOrDefault(b => Same(b.Unit, said.Unit));
            if (before?.IncidentId is { } old && old != incidentId && before.Status != "available" && Responding.Contains(said.Status))
                rows.Add(new UnitStatusRow { Unit = said.Unit, Status = "available", IncidentId = old });
            rows.Add(new UnitStatusRow { Unit = said.Unit, Status = said.Status, IncidentId = incidentId });
        }
        return rows;
    }

    /// <summary>
    /// The status of an incident given its units, starting from the one the AI gave it: cleared once
    /// every unit has left, and not cleared by one unit leaving while another is still on scene.
    /// </summary>
    public static string? IncidentStatus(string? stated, IReadOnlyCollection<UnitStatusRow> units)
    {
        if (units.Count == 0) return stated;
        if (units.All(u => Left.Contains(u.Status))) return "cleared";
        if (stated is not null and not "cleared") return stated;
        return new[] { "on_scene", "en_route", "dispatched" }.FirstOrDefault(s => units.Any(u => u.Status == s)) ?? stated;
    }

    /// <summary>"Rescue 2 available; Medic 1 at hospital".</summary>
    public static string Describe(IEnumerable<UnitStatus> heard) =>
        string.Join("; ", heard.Select(s => $"{s.Unit ?? "All companies"} {s.Status.Replace('_', ' ')}"));

    private static bool Same(string? a, string? b) => a is not null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
