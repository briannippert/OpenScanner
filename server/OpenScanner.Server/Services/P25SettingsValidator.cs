using System.Globalization;
using OpenScanner.Server.Models;

namespace OpenScanner.Server.Services;

/// <summary>Checks and normalizes a channel's P25 Phase 2 and trunking settings.</summary>
public static class P25SettingsValidator
{
    private const string NacError = "With a WACN and system ID, the NAC must be one to three hex digits, such as 293.";

    /// <returns>An error to show the user, or null.</returns>
    public static string? Apply(Channel channel)
    {
        if (string.Equals(channel.Mode, "P25", StringComparison.OrdinalIgnoreCase) && channel.P25Phase is not (null or 1 or 2))
            return "The P25 phase must be 1 or 2.";

        if (!channel.IsP25Phase2 || channel.IsOnRadio)
        {
            channel.P25Phase = channel.P25Slot = null;
            channel.P25Wacn = channel.P25SystemId = null;
        }

        channel.P25Trunking &= string.Equals(channel.Mode, "P25", StringComparison.OrdinalIgnoreCase) && !channel.IsOnRadio;
        if (channel.P25Trunking)
        {
            // The control channel announces these for each call.
            channel.P25Slot = null;
            channel.P25Wacn = channel.P25SystemId = null;
            if (ParseTalkgroups(channel.P25Talkgroups) is not { } talkgroups)
                return "Enter talkgroups as numbers from 1 to 65535, separated by commas.";
            channel.P25Talkgroups = talkgroups.Count > 0 ? string.Join(", ", talkgroups) : null;
            return null;
        }
        channel.P25Talkgroups = null;
        if (!channel.IsP25Phase2) return null;

        if (channel.P25Slot is not (null or 1 or 2)) return "The P25 slot must be 1 or 2, or empty for both.";

        channel.P25Wacn = Normalize(channel.P25Wacn);
        channel.P25SystemId = Normalize(channel.P25SystemId);
        if (channel.P25Wacn == null && channel.P25SystemId == null) return null;
        if (channel.P25Wacn == null || channel.P25SystemId == null) return "Enter both the WACN and the system ID, or neither.";
        if (ParseId(channel.P25Wacn, 5) == null) return "The WACN must be one to five hex digits, such as BEE00.";
        if (ParseId(channel.P25SystemId, 3) == null) return "The system ID must be one to three hex digits, such as 2D1.";
        return ParseNac(channel.Tone) == null ? NacError : null;
    }

    /// <summary>The talkgroups in a list, or null if something in it isn't one.</summary>
    internal static IReadOnlyList<int>? ParseTalkgroups(string? text)
    {
        var talkgroups = new List<int>();
        foreach (string part in (text ?? "").Split([',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out int id) || id is < 1 or > 65535) return null;
            if (!talkgroups.Contains(id)) talkgroups.Add(id);
        }
        return talkgroups;
    }

    /// <summary>
    /// What dsd-fme's -X takes: WACN, system ID and NAC as one hex number. Null unless all three are known.
    /// </summary>
    internal static string? ScramblerId(Channel channel) =>
        ParseId(channel.P25Wacn, 5) is int wacn && ParseId(channel.P25SystemId, 3) is int system && ParseNac(channel.Tone) is int nac
            ? $"{wacn:X5}{system:X3}{nac:X3}"
            : null;

    // Imported labels read "293", "293 NAC" or "NAC 293".
    private static int? ParseNac(string? tone) =>
        ParseId((tone ?? "").Replace("NAC", "", StringComparison.OrdinalIgnoreCase), 3);

    // dsd-fme takes all zeros and all ones to mean unknown.
    private static int? ParseId(string? text, int digits)
    {
        text = Normalize(text);
        return text != null && text.Length <= digits
            && int.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int value)
            && value > 0 && value < (1 << (4 * digits)) - 1 ? value : null;
    }

    private static string? Normalize(string? text)
    {
        text = text?.Trim().ToUpperInvariant();
        if (text?.StartsWith("0X", StringComparison.Ordinal) == true) text = text[2..];
        return string.IsNullOrEmpty(text) ? null : text;
    }
}
