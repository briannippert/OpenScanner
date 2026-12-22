using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using OpenScanner.Server.Models;
using OpenScanner.Server.Services;

namespace OpenScanner.Server.Decoders;

/// <summary>
/// DMR Tier II conventional (repeater and simplex) via dsd-fme. Line formats referenced below
/// are from build_deps/dsd-fme/src (dmr_bs.c, dmr_ms.c, dmr_dburst.c, dmr_flco.c).
/// </summary>
public class DMR : DSDBase
{
    private Channel? _channel => CurrentChannel;

    // Voice sync:  "Sync: +DMR  [SLOT1]  slot2  | Color Code=01 | VC2"
    // Data sync:   "Sync: +DMR  [slot1]  slot2  | Color Code=01 | IDLE" (lower-case brackets)
    // Call LC:     " SLOT 1 TGT=1234 SRC=5678 Group Emergency Call"
    private static readonly Regex SlotRegex =
        new(@"\[SLOT([12])\]|\bSLOT ([12])\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex ColorCodeRegex =
        new(@"Color Code=(\d+)", RegexOptions.Compiled);

    // A voice burst: "| VC1".."| VC6", "| VC1*" (late entry) and "| VC*" (MS/simplex mono).
    private static readonly Regex VoiceBurstRegex =
        new(@"\|\s*VC[\d*]", RegexOptions.Compiled);

    private static readonly Regex TgtSrcRegex =
        new(@"TGT=(\d+)\s+SRC=(\d+)", RegexOptions.Compiled);

    // dmr_flco.c prints "Emergency" after the call type when service-options bit 7 is set.
    private static readonly Regex EmergencyRegex =
        new(@"\bEmergency\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex AnsiRegex =
        new(@"\x1B\[[0-9;]*[A-Za-z]", RegexOptions.Compiled);

    private readonly RadioDataStore? _data;
    private DmrDataParser? _parser;

    public DMR(ILogger<DMR> logger, RadioDataStore? data = null) : base(logger)
    {
        _data = data;
    }

    public override string GetCommandLine(Channel channel)
    {
        Bind(channel);

        // 48000 Hz: required — dsd-fme -s only accepts 48000 or 96000.
        // -fs: DMR TDMA BS and MS Simplex.
        // -ma: auto-select modulation optimizer — more robust than forcing -mg (GFSK).
        // -V: which slot(s) to synthesize voice for — the configured slot, or both (3).
        // Do NOT pass the talkgroup as -I (TG hold). TG hold mutes a slot until its talkgroup
        // is known (dsd_audio2.c compares against state->lasttg, which starts at 0), and the
        // scanner locks on after a call has started, missing the voice header that carries
        // it. Every burst is then muted until an embedded LC decodes cleanly, which on a
        // marginal (or pulsed simplex) signal can be the whole call. The talkgroup filter is
        // applied in ParseMetadata instead.
        //
        // Audio: in -fs mode dsd-fme always writes 8 kHz interleaved STEREO (L=slot 1,
        // R=slot 2). When only one slot is enabled, or only one slot carries voice, it copies
        // that slot to both channels, so ffmpeg's -ac 2 -> -ac 1 downmix yields full level.
        // There was once a volume=2.0 here on the theory that R was silent; it isn't, and the
        // doubling clipped every call.
        int captureRate = 48000;
        int outputRate = 48000;
        int dsdOutputRate = 8000;
        string rtlMode = "fm";

        int voiceSlots = channel.DmrSlot is 1 or 2 ? channel.DmrSlot.Value : 3;
        string dsdArgs = $"-fs -ma -V {voiceSlots}{DsdKeys.Arguments(channel)}";

        // -l 0: no squelch, for the same reason as P25 — dsd-fme needs an unbroken sample
        // stream to hold TDMA sync. This was already implicit (rtl_fm defaults to 0); it is
        // now explicit so it cannot be "tidied" back into a squelched pipeline.
        string source = InputSource ?? $"{PlatformTools.ShellWord(PlatformTools.RtlFm)} -f {Mhz(channel.Frequency)}M -s {captureRate} -r {outputRate} {Tuning.RtlFmArgs()} -l 0 -M {rtlMode} -";

        return $"{SourceStage(source)}{PlatformTools.Stdbuf("-i0 -o0")}{PlatformTools.ShellWord(PlatformTools.DsdFme)} {dsdArgs} -i - -o - -s {outputRate} | {PlatformTools.Stdbuf("-o0")}{PlatformTools.ShellWord(PlatformTools.Ffmpeg)} -f s16le -ar {dsdOutputRate} -ac 2 -probesize 32 -analyzeduration 0 -i - -f s16le -ar 48000 -ac 1 -fflags nobuffer -flags low_delay -flush_packets 1 - -loglevel quiet";
    }

    /// <summary>Test hook: parse one dsd-fme stderr line.</summary>
    internal void ParseLine(string line) => ParseMetadata(line);

    /// <summary>Test hook: bind the channel without building a command line.</summary>
    internal void SetChannel(Channel channel) => Bind(channel);

    internal override void Bind(Channel channel)
    {
        base.Bind(channel);
        if (_data != null) _parser = new DmrDataParser(channel, _data.Enqueue, Time);
        for (int i = 0; i < _slotEncryption.Length; i++)
            _slotEncryption[i] = new EncryptionTracker(Time) { Keys = channel.EncryptionKeys ?? [] };
        Array.Clear(_slotVoice);
        Array.Clear(_slotEnding);
        Array.Clear(_slotBlockedEmergency);
        Array.Clear(_slotHeldIds);
    }

    // " Slot 1 DMR PI H- ALG ID: 21; KEY ID: 01; MI(32): ..." (privacy header), "PI C-" (its
    // continuation) and "LE SB" (late entry, repeated through the call).
    private static readonly Regex AlgorithmRegex =
        new(@"Slot ([12]) DMR (?:PI [HC]-|LE SB) ALG ID: ([0-9A-F]{2}); KEY ID: ([0-9A-F]{2});(?: MI\((\d+)\))?", RegexOptions.Compiled);

    // dsd-fme doesn't end every line it prints, so a sync line can follow one about the other slot.
    private static readonly Regex SyncStartRegex =
        new(@"(?=\d\d:\d\d:\d\d Sync:)", RegexOptions.Compiled);

    private readonly EncryptionTracker[] _slotEncryption =
        Enumerable.Range(0, 3).Select(_ => new EncryptionTracker(TimeProvider.System)).ToArray();
    // When each slot last carried voice, and whether it could be played.
    private readonly (long At, bool Blocked)?[] _slotVoice = new (long, bool)?[3];
    // A terminator was seen; the next voice burst is a new call.
    private readonly bool[] _slotEnding = new bool[3];
    private readonly bool[] _slotBlockedEmergency = new bool[3];

    // Per-slot state carried between lines: voice-burst lines carry the color code but not
    // the talkgroup, call-LC lines the reverse, so each filter has to remember what the
    // other kind of line said. Index 0 = no slot marker, 1 and 2 = TDMA slots.
    private readonly int?[] _slotColorCode = new int?[3];
    private readonly int?[] _slotTalkgroup = new int?[3];

    // IDs from a call LC that arrived before the slot's color code was known, for the voice burst
    // that settles it. Without them the recording started unnamed until the LC was repeated.
    private readonly (int? Src, int? Tgt, long At)?[] _slotHeldIds = new (int?, int?, long)?[3];
    private static readonly TimeSpan HeldIdsLifetime = TimeSpan.FromSeconds(2);

    protected override void ParseMetadata(string line)
    {
        foreach (var part in SyncStartRegex.Split(AnsiRegex.Replace(line, "")))
            if (part.Length > 0) ParsePart(part);
    }

    private void ParsePart(string line)
    {
        var slotMatch = SlotRegex.Match(line);
        // MS/direct-mode (simplex) lines carry no slot marker, but dsd-fme forces simplex to
        // slot 1 (dmr_ms.c) and prints its call LC as "SLOT 1", so file them together.
        int slot = slotMatch.Success
            ? int.Parse(slotMatch.Groups[1].Success ? slotMatch.Groups[1].Value : slotMatch.Groups[2].Value)
            : line.Contains("MS/DM") ? 1 : 0;

        // Track color code from every sync line (voice or data), so a co-channel repeater's
        // call LC — which carries no color code — is rejected too. "XX" (undecoded) is ignored.
        var ccMatch = ColorCodeRegex.Match(line);
        if (ccMatch.Success && int.TryParse(ccMatch.Groups[1].Value, out var cc))
            _slotColorCode[slot] = cc;

        _parser?.Parse(line, slot, ccMatch.Success ? _slotColorCode[slot] : null);

        // An idle slot has no call, so forget its talkgroup — otherwise a late-entry voice
        // burst of the next call would inherit the previous call's talkgroup.
        if (line.Contains("IDLE")) _slotTalkgroup[slot] = null;
        if (line.Contains("IDLE") || line.Contains("| TLC")) _slotHeldIds[slot] = null;

        // Only voice counts as activity. Idle bursts, CSBKs, data headers and sync errors are
        // sent by a repeater in hang time or beaconing; treating them as activity kept the
        // channel "busy" and produced recordings of dead air.
        bool isVoiceBurst = line.Contains("Sync:") && VoiceBurstRegex.IsMatch(line);
        var call = TgtSrcRegex.Match(line);
        bool isCallLc = call.Success;

        TrackEncryption(line, slot, isVoiceBurst, isCallLc);

        if (!isVoiceBurst && !isCallLc) return;

        // Record the call's talkgroup and source before any filter can return early, so a call
        // LC that is itself held back (e.g. color code not yet known) still tags the voice
        // bursts that follow it.
        int? src = null;
        int? tgt = null;
        if (isCallLc)
        {
            if (int.TryParse(call.Groups[1].Value, out var t)) tgt = t;
            if (int.TryParse(call.Groups[2].Value, out var s)) src = s;
            _slotTalkgroup[slot] = tgt;
        }

        var encryption = _slotEncryption[slot];
        bool blocked = encryption.IsBlocked;
        if (slot == 0 || _channel?.DmrSlot is not int voiced || slot == voiced)
        {
            // Both slots come out mixed together, so mute only when neither can be played.
            _slotVoice[slot] = (Time.GetTimestamp(), blocked);
            var current = _slotVoice.Where(v => v != null && Time.GetElapsedTime(v.Value.At) < TimeSpan.FromSeconds(1)).ToList();
            SetAudioMuted(current.All(v => v!.Value.Blocked));
        }

        // Slot filter. Lines with no slot (MS/simplex mono) pass.
        if (slot != 0 && _channel?.DmrSlot is int wantSlot && slot != wantSlot) return;

        // With a color code configured, wait until the slot's is known: the first call LC of a
        // simplex call is printed while dsd-fme still shows "Color Code=XX", and letting it
        // through would start a recording for a co-channel user on a different color code.
        if (_channel?.DmrColorCode is int wantCc && _slotColorCode[slot] != wantCc)
        {
            bool hold = isCallLc && _slotColorCode[slot] == null && !_slotEnding[slot];
            _slotHeldIds[slot] = hold ? (src, tgt, Time.GetTimestamp()) : null;
            return;
        }

        // Talkgroup filter: voice bursts inherit the slot's last call LC talkgroup, and until a
        // call LC has said which talkgroup this is, nothing counts. Joining a call late (as the
        // scanner does) means voice bursts arrive before any LC; newer dsd-fme builds also skip
        // printing the voice header, so even a call caught from its start opens with a voice
        // burst. Letting those through recorded other talkgroups' calls.
        int? lineTg = tgt ?? _slotTalkgroup[slot];
        if (_channel?.DmrTalkgroup is int wantTg && lineTg != wantTg)
            return;

        if (blocked)
        {
            // An emergency is worth an alert even when the voice can't be played, but only one per
            // call: activity otherwise keeps the scanner on the channel.
            if (isCallLc && EmergencyRegex.IsMatch(line) && !_slotBlockedEmergency[slot])
            {
                _slotBlockedEmergency[slot] = true;
                RaiseActivity(src, tgt, "EMRG");
            }
            if (encryption.BlockedLabel("Basic Privacy") is string label) RaiseEncrypted(label);
            return;
        }
        _slotBlockedEmergency[slot] = false;

        if (!isCallLc && _slotHeldIds[slot] is { } held && Time.GetElapsedTime(held.At) < HeldIdsLifetime)
            (src, tgt) = (held.Src, held.Tgt);
        _slotHeldIds[slot] = null;

        string? tone = isCallLc && EmergencyRegex.IsMatch(line) ? "EMRG" : null;
        RaiseActivity(src, tgt, tone);
    }

    private void TrackEncryption(string line, int slot, bool isVoiceBurst, bool isCallLc)
    {
        var tracker = _slotEncryption[slot];

        if (line.Contains("| TLC")) _slotEnding[slot] = true;
        else if (line.Contains("| VLC") || line.Contains("IDLE") || (isVoiceBurst && _slotEnding[slot]))
        {
            tracker.Reset();
            _slotEnding[slot] = false;
        }

        if (isVoiceBurst) tracker.Touch();

        // The terminator repeats the call's LC. It says nothing about the next call.
        if (isCallLc && !_slotEnding[slot])
        {
            if (line.Contains("Encrypted")) tracker.MarkEncrypted();
            else tracker.MarkClear();
        }

        foreach (Match m in AlgorithmRegex.Matches(line))
        {
            int alg = Convert.ToInt32(m.Groups[2].Value, 16);
            int keyId = Convert.ToInt32(m.Groups[3].Value, 16);
            // A 40-bit MI is Hytera's own scheme. Otherwise dsd-fme takes 0x01 and 0x21 alike as RC4,
            // and so on for the rest of the standard algorithms.
            bool standard = alg < 0x28 && m.Groups[4].Value != "40";
            string? type = !standard ? null : (alg & 0x07) switch
            {
                1 => ChannelKeyTypes.Rc4,
                4 => ChannelKeyTypes.Aes128,
                5 => ChannelKeyTypes.Aes256,
                _ => null,
            };
            _slotEncryption[int.Parse(m.Groups[1].Value)].MarkAlgorithm(
                type, type != null ? ChannelKeyTypes.Label(type) : $"Algorithm {alg:X2}", keyId);
        }
    }
}
