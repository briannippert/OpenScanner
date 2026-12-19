using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using OpenScanner.Server.Models;
using OpenScanner.Server.Services;

namespace OpenScanner.Server.Decoders;

/// <summary>P25 voice. Phase 2 is in P25.Phase2.cs.</summary>
public partial class P25 : DSDBase
{
    // Matches: "Group Voice Channel User - Group 12345 Source 67890"
    private static readonly Regex GroupCallRegex =
        new(@"Group\s+(\d+)\s+Source\s+(\d+)", RegexOptions.Compiled);

    // Matches: "Unit to Unit Voice Channel User - Target 12345 Source 67890"
    private static readonly Regex UnitCallRegex =
        new(@"Target\s+(\d+)\s+Source\s+(\d+)", RegexOptions.Compiled);

    // Matches: "TGT: 12345; SRC: 67890;" (extended unit-to-unit)
    private static readonly Regex ExtendedCallRegex =
        new(@"TGT:\s*(\d+).*?SRC:\s*(\d+)", RegexOptions.Compiled);

    // dsd-fme prints "Emergency" ahead of the LCW call type when the service-options emergency
    // bit is set (p25_lcw.c), and "EMERGENCY"/"[EMERGENCY]" on some other paths.
    private static readonly Regex EmergencyRegex =
        new(@"\bEmergency\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // dsd-fme wraps much of its output in ANSI colour codes (KYEL/KRED/KNRM).
    private static readonly Regex AnsiRegex =
        new(@"\x1B\[[0-9;]*[A-Za-z]", RegexOptions.Compiled);

    // " HDU  ALG ID: 0x84 KEY ID: 0x0012 MI: ..." at the start of a call and " LDU2 ALG ID: ..."
    // every 360 ms during it.
    private static readonly Regex AlgorithmRegex =
        new(@"\b(?:HDU|LDU2)\s+ALG ID: 0x(?<alg>[0-9A-F]{2}) KEY ID: 0x(?<key>[0-9A-F]{4})", RegexOptions.Compiled);

    // An emergency is worth an alert even when the voice can't be played, but only one per call:
    // activity otherwise keeps the scanner on the channel.
    private bool _blockedEmergencyRaised;

    private EncryptionTracker? _encryption;
    private EncryptionTracker Encryption => _encryption ??= new EncryptionTracker(Time);

    private readonly RadioDataStore? _data;
    private P25DataParser? _parser;

    public P25(ILogger<P25> logger, RadioDataStore? data = null) : base(logger)
    {
        _data = data;
    }

    internal override void Bind(Channel channel)
    {
        base.Bind(channel);
        if (_data != null) _parser = new P25DataParser(channel.Configured, _data.Enqueue, Time);
        _encryption = new EncryptionTracker(Time) { Keys = channel.EncryptionKeys ?? [] };
        BindPhase2(channel);
    }

    public override string GetCommandLine(Channel channel)
    {
        int captureRate = 48000;
        int outputRate = 48000;
        int dsdOutputRate = 8000;
        string rtlMode = "fm";
        string dsdArgs = (channel.IsP25Phase2 ? Phase2Arguments(channel) : "-f1") + DsdKeys.Arguments(channel);
        int dsdChannels = channel.IsP25Phase2 ? 2 : 1;

        // -l 0: no squelch. rtl_fm's squelch gates the sample stream, and dsd-fme needs a
        // continuous one to hold C4FM symbol sync — chopping it costs the opening syllables of
        // every call and breaks marginal signals outright.
        string source = InputSource ?? $"{PlatformTools.ShellWord(PlatformTools.RtlFm)} -f {Mhz(channel.Frequency)}M -s {captureRate} -r {outputRate} {Tuning.RtlFmArgs()} -l 0 -M {rtlMode} -";

        return $"{SourceStage(source)}{PlatformTools.Stdbuf("-i0 -o0")}{PlatformTools.ShellWord(PlatformTools.DsdFme)} {dsdArgs} -i - -o - -s {outputRate} | {PlatformTools.Stdbuf("-o0")}{PlatformTools.ShellWord(PlatformTools.Ffmpeg)} -f s16le -ar {dsdOutputRate} -ac {dsdChannels} -probesize 32 -analyzeduration 0 -i - -f s16le -ar {outputRate} -ac 1 -fflags nobuffer -flags low_delay -flush_packets 1 - -loglevel quiet";
    }

    /// <summary>Test hook: parse one dsd-fme stderr line.</summary>
    internal void ParseLine(string line) => ParseMetadata(line);

    protected override void ParseMetadata(string line)
    {
        line = AnsiRegex.Replace(line, "");
        if (CurrentChannel?.IsP25Phase2 == true)
        {
            ParsePhase2(line);
            return;
        }
        _parser?.Parse(line);
        if (line.TrimStart().StartsWith("Text:", StringComparison.Ordinal)) return;

        // Sync alone says nothing about voice. Some repeaters send dozens of TDUs
        // per second while idle. Those must neither start a recording nor reset
        // the activity timer. DSD-FME also names both LDUs in a rejection message.
        if (line.Contains("TSBK") || line.Contains("Ignoring LDU")) return;
        bool isEmergency = EmergencyRegex.IsMatch(line);
        bool voice = line.Contains("LDU1") || line.Contains("LDU2") ||
            line.Contains("Voice Channel User") || ExtendedCallRegex.IsMatch(line);
        // An HDU can establish muting before the first voice frame arrives.
        if (!voice && !isEmergency && !AlgorithmRegex.IsMatch(line)) return;

        TrackEncryption(line);
        bool blocked = Encryption.IsBlocked;
        SetAudioMuted(blocked);

        int? src = null;
        int? tgt = null;

        // "Group Voice Channel User - Group 12345 Source 67890"
        var m = GroupCallRegex.Match(line);
        if (m.Success)
        {
            if (int.TryParse(m.Groups[1].Value, out var g)) tgt = g;
            if (int.TryParse(m.Groups[2].Value, out var s)) src = s;
        }
        else
        {
            // "Unit to Unit Voice Channel User - Target 12345 Source 67890"
            m = UnitCallRegex.Match(line);
            if (m.Success)
            {
                if (int.TryParse(m.Groups[1].Value, out var t)) tgt = t;
                if (int.TryParse(m.Groups[2].Value, out var s)) src = s;
            }
            else
            {
                // "TGT: 12345; SRC: 67890;"
                m = ExtendedCallRegex.Match(line);
                if (m.Success)
                {
                    if (int.TryParse(m.Groups[1].Value, out var t)) tgt = t;
                    if (int.TryParse(m.Groups[2].Value, out var s)) src = s;
                }
            }
        }

        if (blocked)
        {
            if (isEmergency && !_blockedEmergencyRaised) RaiseActivity(src, tgt, "EMRG");
            _blockedEmergencyRaised |= isEmergency;
            if (Encryption.BlockedLabel("Encrypted") is string label) RaiseEncrypted(label);
            return;
        }
        _blockedEmergencyRaised = false;
        if (!voice && !isEmergency) return;

        string? tone = isEmergency ? "EMRG" : null;
        RaiseActivity(src, tgt, tone);
    }

    private void TrackEncryption(string line)
    {
        // Voice frames that omit the algorithm inherit the current call's state.
        Encryption.Touch();

        var m = AlgorithmRegex.Match(line);
        if (m.Success)
        {
            MarkAlgorithm(Encryption, m);
        }
        // The link control's encrypted bit arrives before the algorithm when joining a call late.
        // Many systems never set it, so its absence says nothing.
        else if (Encryption.IsUnknown && line.Contains("Encrypted"))
        {
            Encryption.MarkEncrypted();
        }
    }

    private static void MarkAlgorithm(EncryptionTracker tracker, Match m)
    {
        int alg = Convert.ToInt32(m.Groups["alg"].Value, 16);
        int keyId = Convert.ToInt32(m.Groups["key"].Value, 16);
        if (alg is 0x80 or 0)
        {
            tracker.MarkClear();
            return;
        }
        string? type = alg switch
        {
            0xAA => ChannelKeyTypes.Adp,
            0x81 => ChannelKeyTypes.Des,
            0x89 => ChannelKeyTypes.Aes128,
            0x84 => ChannelKeyTypes.Aes256,
            _ => null,
        };
        tracker.MarkAlgorithm(type, type != null ? ChannelKeyTypes.Label(type) : $"Algorithm {alg:X2}", keyId);
    }
}
