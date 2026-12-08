using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OpenScanner.Server.Services;

/// <summary>
/// Picks the problems out of the service's systemd journal for a support package: warnings, errors,
/// crashes, and systemd's own messages about the service. Everything else is dropped, because
/// versions before the support package was made shareable logged transcripts and addresses.
/// </summary>
public static partial class SupportJournal
{
    /// <summary>Parses <c>journalctl -o json</c> output and returns the newest problems, oldest first.</summary>
    public static List<string> ExtractProblems(string? json, int maxEntries)
    {
        var entries = new List<string>();
        StringBuilder? current = null;
        var crash = false;

        void Finish()
        {
            if (current != null) entries.Add(current.ToString());
            current = null;
            crash = false;
        }

        foreach (var line in (json ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!TryParse(line, out var time, out var source, out var message)) continue;

            if (source == "systemd")
            {
                Finish();
                entries.Add($"{time} [systemd] {message}");
            }
            else if (Header().Match(message) is { Success: true } header)
            {
                Finish();
                if (header.Groups[1].Value is "warn" or "fail" or "crit") current = new StringBuilder($"{time} {message}");
            }
            else if (message.StartsWith("Unhandled exception", StringComparison.Ordinal))
            {
                Finish();
                current = new StringBuilder($"{time} {message}");
                crash = true;
            }
            // The console logger indents the lines of an entry. A crash trace isn't indented.
            else if (crash || message.StartsWith("      ", StringComparison.Ordinal))
            {
                current?.Append('\n').Append(message);
            }
            else
            {
                Finish();
            }
        }
        Finish();

        return entries.TakeLast(maxEntries)
            // Older versions logged Whisper's output, which is the transcript, at the end of its errors.
            .Select(e => WhisperOutput().Replace(e, "$1[removed]"))
            .ToList();
    }

    private static bool TryParse(string line, out string time, out string source, out string message)
    {
        time = source = message = "";
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            // The message is an array of bytes, not a string, when it has unprintable characters. Skip those.
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("MESSAGE", out var m) || m.ValueKind != JsonValueKind.String) return false;
            message = m.GetString()!;
            if (root.TryGetProperty("SYSLOG_IDENTIFIER", out var s) && s.ValueKind == JsonValueKind.String) source = s.GetString()!;
            if (root.TryGetProperty("__REALTIME_TIMESTAMP", out var t) && long.TryParse(t.GetString(), out var micros))
                time = DateTimeOffset.FromUnixTimeMilliseconds(micros / 1000).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    [GeneratedRegex(@"^(trce|dbug|info|warn|fail|crit): ")]
    private static partial Regex Header();

    [GeneratedRegex(@"(\n\s*Stdout: ).*", RegexOptions.Singleline)]
    private static partial Regex WhisperOutput();
}
