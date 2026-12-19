using System.Text.RegularExpressions;
using OpenScanner.Server.Models;
using OpenScanner.Server.Services;

namespace OpenScanner.Server.Decoders;

/// <remarks>
/// Phase 2 (TDMA): two voice channels take turns on one frequency. dsd-fme numbers them 0 and 1;
/// to users they are slots 1 and 2.
/// </remarks>
public partial class P25
{
    // "12:55:27        P25p2 LCH 0  4V 1": a voice frame. Control messages start the same way,
    // "P25p2 SACCH  MAC_ACTIVE", and their contents follow on lines of their own.
    private static readonly Regex Phase2FrameRegex =
        new(@"P25p2 \w+ *(?<lch>[01])?.*? (?:(?<voice>[42]V)\b|MAC_(?<mac>[A-Z_]+))", RegexOptions.Compiled);

    // " VCH 0 - TG 1 SRC 2" (start of a call), " VCH 0 - TG: 1; SRC: 2;" and " VCH 0 - TGT: 1; SRC 2;"
    // (during one), " VCH 0 - Super Group 1 SRC 2" (a patch).
    private static readonly Regex Phase2CallRegex =
        new(@"VCH [01] - (?:TGT?|Super Group):?\s*(?<tgt>\d+);?\s*SRC:?\s*(?<src>\d+)", RegexOptions.Compiled);

    private static readonly Regex Phase2SlotRegex = new(@"\bVCH ([01]) -", RegexOptions.Compiled);

    // "         ALG ID: 0x84 KEY ID: 0x0002 MI: 0x... MPTT" at the start of a call, on the line after
    // its IDs, and " VCH 0 - ALG ID: ... ESSB" every 360 ms during it.
    private static readonly Regex Phase2AlgorithmRegex =
        new(@"ALG ID: 0x(?<alg>[0-9A-F]{2}) KEY ID: 0x(?<key>[0-9A-F]{4})", RegexOptions.Compiled);

    /// <summary>
    /// dsd-fme prints an algorithm after every 2V frame of an encrypted call and nothing in a clear
    /// one, or when the frame is damaged. This many in a row without one mean a clear call.
    /// </summary>
    private const int ClearAfterFrames = 4;

    private sealed class Slot(EncryptionTracker encryption)
    {
        public EncryptionTracker Encryption { get; } = encryption;
        public int FramesWithoutAlgorithm { get; set; }
        public bool EmergencyRaised { get; set; }
        public long? VoiceAt { get; set; }
    }

    private Slot[] _slots = [];
    private string? _mac;       // the control message whose contents are being read
    private int _macSlot;

    /// <summary>The dsd-fme arguments for a Phase 2 channel, without its keys.</summary>
    private static string Phase2Arguments(Channel channel)
    {
        // It writes both slots as 8 kHz stereo, and one slot to both sides when only that one has voice.
        string args = $"-f2 -V {channel.P25Slot ?? 3}";
        return P25SettingsValidator.ScramblerId(channel) is string id ? $"{args} -X {id}" : args;
    }

    private void BindPhase2(Channel channel)
    {
        _mac = null;
        _slots = !channel.IsP25Phase2 ? [] : [.. Enumerable.Range(0, 2).Select(_ =>
            new Slot(new EncryptionTracker(Time) { Keys = channel.EncryptionKeys ?? [] }))];
    }

    private bool IsWanted(int slot) => CurrentChannel?.P25Slot is not int wanted || wanted == slot + 1;

    private void ParsePhase2(string line)
    {
        if (line.Contains("P25p2 ") || line.Contains("Sync:"))
        {
            var frame = Phase2FrameRegex.Match(line);
            _mac = frame.Groups["mac"].Success ? frame.Groups["mac"].Value : null;
            if (frame.Groups["voice"].Success && frame.Groups["lch"].Success)
                OnPhase2Voice(int.Parse(frame.Groups["lch"].Value), endsSuperframe: frame.Groups["voice"].Value == "2V");
            return;
        }

        var slotMatch = Phase2SlotRegex.Match(line);
        if (slotMatch.Success) _macSlot = int.Parse(slotMatch.Groups[1].Value);
        var slot = _slots[_macSlot];

        var algorithm = Phase2AlgorithmRegex.Match(line);
        if (algorithm.Success)
        {
            MarkAlgorithm(slot.Encryption, algorithm);
            slot.FramesWithoutAlgorithm = 0;
            UpdatePhase2Mute();
            ReportBlocked(_macSlot);
            return;
        }

        var call = Phase2CallRegex.Match(line);
        if (!call.Success) return;
        switch (_mac)
        {
            case "PTT":
                // A new call. If it is encrypted the next line says so.
                slot.Encryption.Reset();
                slot.EmergencyRaised = false;
                break;
            case "ACTIVE":
                if (line.Contains("Encrypted"))
                {
                    slot.FramesWithoutAlgorithm = 0;
                    if (slot.Encryption.IsUnknown) slot.Encryption.MarkEncrypted();
                }
                break;
            case "END_PTT":
                slot.Encryption.Reset();
                slot.EmergencyRaised = false;
                return;
            default:
                // An idle or control channel can repeat the last call's IDs.
                return;
        }

        if (!IsWanted(_macSlot)) return;
        int? tgt = Id(call.Groups["tgt"].Value), src = Id(call.Groups["src"].Value);
        bool blocked = slot.Encryption.IsBlocked;
        if (EmergencyRegex.IsMatch(line) && !(blocked && slot.EmergencyRaised))
        {
            slot.EmergencyRaised = true;
            RaiseActivity(src, tgt, "EMRG");
        }
        else if (!blocked) RaiseActivity(src, tgt, null);
        ReportBlocked(_macSlot);
    }

    private void OnPhase2Voice(int index, bool endsSuperframe)
    {
        var slot = _slots[index];
        slot.Encryption.Touch();
        if (endsSuperframe && ++slot.FramesWithoutAlgorithm > ClearAfterFrames) slot.Encryption.Reset();
        if (!IsWanted(index)) return;

        slot.VoiceAt = Time.GetTimestamp();
        UpdatePhase2Mute();
        if (slot.Encryption.IsBlocked) ReportBlocked(index);
        else RaiseActivity(null, null, null);
    }

    /// <summary>Both slots come out mixed together, so mute only when neither can be played.</summary>
    private void UpdatePhase2Mute()
    {
        bool any = false, playable = false;
        for (int i = 0; i < _slots.Length; i++)
        {
            if (!IsWanted(i) || _slots[i].VoiceAt is not long at || Time.GetElapsedTime(at) >= TimeSpan.FromSeconds(1)) continue;
            any = true;
            playable |= !_slots[i].Encryption.IsBlocked;
        }
        SetAudioMuted(any && !playable);
    }

    private void ReportBlocked(int index)
    {
        if (IsWanted(index) && _slots[index].Encryption.BlockedLabel("Encrypted") is string label) RaiseEncrypted(label);
    }

    // Zero means the system didn't say.
    private static int? Id(string text) => int.TryParse(text, out int id) && id > 0 ? id : null;
}
