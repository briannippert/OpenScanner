using System.Globalization;
using System.Text.RegularExpressions;

namespace OpenScanner.Server.Trunking;

/// <summary>A voice call a control channel has announced.</summary>
/// <param name="FrequencyHz">Where the call is.</param>
/// <param name="Slot">The time slot (1 or 2) of a Phase 2 call, or null for Phase 1.</param>
/// <param name="Talkgroup">Who the call is for.</param>
/// <param name="Source">The radio that asked for it, if the message says.</param>
/// <param name="Encrypted">Null when the message doesn't say. Repeats of an announcement don't.</param>
internal readonly record struct TrunkGrant(long FrequencyHz, int? Slot, int Talkgroup, int? Source, bool? Encrypted);

/// <summary>
/// Reads a P25 control channel from what dsd-fme prints about it, in either phase. A call names its
/// frequency by a channel number, which only means something with the channel plan sent alongside.
/// </summary>
internal sealed partial class P25TrunkParser(TimeProvider? time = null)
{
    // dsd-fme from 12 December 2026 prints a channel plan on one line:
    // " Iden: 3; Base Frequency: 762006250 Hz; Spacing: 12500 Hz; TX Offset: +30000000 Hz; TDMA;"
    [GeneratedRegex(@"Iden: (?<id>\d+); Base Frequency: (?<base>\d+) Hz;.* Spacing: (?<spacing>\d+) Hz;.* (?<kind>[FT])DMA")]
    private static partial Regex NewPlanRegex();

    // Older versions print "  Channel Identifier [3] Channel Type [3] Transmit Offset [2960]" for TDMA, "BW [5]" for
    // FDMA, then on the next line "  Channel Spacing [064] Base Frequency [09157562] [762006250]".
    [GeneratedRegex(@"Channel Identifier \[(?<id>[0-9A-F])\] (?:BW|Channel Type \[(?<type>[0-9A-F])\])")]
    private static partial Regex PlanRegex();

    [GeneratedRegex(@"Channel Spacing \[(?<spacing>[0-9A-F]+)\] Base Frequency \[(?<base>[0-9A-F]+)\]")]
    private static partial Regex PlanFrequencyRegex();

    [GeneratedRegex(@"WACN \[(?<wacn>[0-9A-F]{5})\] SYSID \[(?<sys>[0-9A-F]{3})\] NAC \[(?<nac>[0-9A-F]{3})\]")]
    private static partial Regex NetworkRegex();

    // "  SVC [44] CHAN [20A0] Group [20400] Source [4390041]"
    // "  SVC [00] CHAN-T [20A0] CHAN-R [20A0] Group [20400][4FB0]"
    // "  Channel 1 [20A0] Group 1 [20400][4FB0] Encrypted"
    // "  CHAN1 [20A0] SG [20400][4FB0] CHAN2 [20A2] SG [20401][4FB1]" (Motorola patches)
    [GeneratedRegex(@"(?:SVC \[(?<svc>[0-9A-F]{2})\] )?(?:CHAN(?:-T|\d)?|Channel \d) \[(?<chan>[0-9A-F]{4})\](?: CHAN-R \[[0-9A-F]{4}\])? (?:Group(?: \d)?|SG) \[(?<tg>\d+)\](?:\[[0-9A-F]{4}\])?(?: Source \[(?<src>\d+)\])?(?: Emergency)?(?<enc> Encrypted)?")]
    private static partial Regex GrantRegex();

    /// <summary>Calls per carrier for each TDMA channel type (TIA-102.AABC).</summary>
    private static int SlotsFor(int type) => type switch { 0 or 1 or 2 => 1, 4 => 4, _ => 2 };

    private readonly record struct Plan(long BaseHz, long SpacingHz, int Slots);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Plan?[] _plans = new Plan?[16];
    private (int Id, int Slots)? _pendingPlan;
    private long? _heardAt;

    public string? Wacn { get; private set; }
    public string? SystemId { get; private set; }
    public string? Nac { get; private set; }

    /// <summary>Whether control messages are arriving. They normally come several times a second.</summary>
    public bool IsReceiving => _heardAt is long at && _time.GetElapsedTime(at) < TimeSpan.FromSeconds(5);

    /// <summary>Reads one line. Returns the calls it announces whose frequency is known.</summary>
    public IReadOnlyList<TrunkGrant> Parse(string line)
    {
        if (line.Contains(" TSBK") || line.Contains(" MAC_")) _heardAt = _time.GetTimestamp();

        if (NewPlanRegex().Match(line) is { Success: true } one)
        {
            // This doesn't give the TDMA channel type. Phase 2 systems use two slots.
            if (int.TryParse(one.Groups["id"].Value, out int id) && id < _plans.Length
                && long.TryParse(one.Groups["base"].Value, out long baseHz) && long.TryParse(one.Groups["spacing"].Value, out long spacingHz))
                _plans[id] = new Plan(baseHz, spacingHz, one.Groups["kind"].Value == "T" ? 2 : 1);
            return [];
        }
        if (PlanRegex().Match(line) is { Success: true } plan)
        {
            _pendingPlan = (Hex(plan, "id"), plan.Groups["type"].Success ? SlotsFor(Hex(plan, "type")) : 1);
            return [];
        }
        if (PlanFrequencyRegex().Match(line) is { Success: true } frequency)
        {
            if (_pendingPlan is var (planId, slots))
                _plans[planId] = new Plan(Hex(frequency, "base") * 5L, Hex(frequency, "spacing") * 125L, slots);
            _pendingPlan = null;
            return [];
        }
        if (NetworkRegex().Match(line) is { Success: true } network)
        {
            (Wacn, SystemId, Nac) = (network.Groups["wacn"].Value, network.Groups["sys"].Value, network.Groups["nac"].Value);
            return [];
        }

        List<TrunkGrant>? grants = null;
        foreach (Match m in GrantRegex().Matches(line))
        {
            int channel = Hex(m, "chan");
            if (!int.TryParse(m.Groups["tg"].Value, out int talkgroup) || talkgroup == 0) continue;
            // Four calls on a carrier isn't a format dsd-fme can decode.
            if (channel == 0xFFFF || _plans[channel >> 12] is not { BaseHz: > 0, Slots: <= 2 } p) continue;

            int number = channel & 0xFFF;
            bool? encrypted = m.Groups["enc"].Success ? true
                : m.Groups["svc"].Success ? (Hex(m, "svc") & 0x40) != 0 : null;
            int? source = int.TryParse(m.Groups["src"].Value, out int src) && src > 0 ? src : null;
            (grants ??= []).Add(new TrunkGrant(p.BaseHz + number / p.Slots * p.SpacingHz,
                p.Slots == 2 ? number % 2 + 1 : null, talkgroup, source, encrypted));
        }
        return grants ?? (IReadOnlyList<TrunkGrant>)[];
    }

    private static int Hex(Match m, string group) =>
        int.Parse(m.Groups[group].Value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
}
