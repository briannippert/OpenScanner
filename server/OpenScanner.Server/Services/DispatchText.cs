using System.Text.RegularExpressions;

namespace OpenScanner.Server.Services;

/// <summary>
/// Tells a spoken dispatch from what Whisper writes for a recording of only paging tones:
/// "Beep.", "Fire.", "Phone ringing. Phone ringing." or "*music*".
/// </summary>
internal static partial class DispatchText
{
    private const int MaxNoiseWords = 3;

    // Sound labels: *music*, [BLANK_AUDIO], (phone ringing).
    [GeneratedRegex(@"\*[^*]*\*|\[[^\]]*\]|\([^)]*\)")]
    private static partial Regex SoundLabel();

    // What Whisper writes over tones or static, mostly echoes of the channel prompt (ChannelPromptBuilder).
    [GeneratedRegex(@"\b(fire radio|police radio|copy,? received,? 10-4|thank you)\b", RegexOptions.IgnoreCase)]
    private static partial Regex StockPhrase();

    [GeneratedRegex(@"\b(fire|police) radio\b", RegexOptions.IgnoreCase)]
    private static partial Regex PromptEcho();

    /// <summary>Whether the text may repeat the channel prompt's "Fire radio." or "Police radio."</summary>
    public static bool EchoesPrompt(string text) => PromptEcho().IsMatch(text);

    /// <summary>
    /// Whether <paramref name="text"/> says enough to be a dispatch: more than
    /// <see cref="MaxNoiseWords"/> words, not counting sound labels and stock phrases, that aren't one short
    /// phrase over and over.
    /// </summary>
    public static bool IsDispatch(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;

        var words = StockPhrase().Replace(SoundLabel().Replace(text, " "), " ")
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(w => new string(w.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant())
            .Where(w => w.Length > 0)
            .ToList();
        if (words.Count <= MaxNoiseWords) return false;

        // Only short phrases: dispatchers read whole dispatches out twice.
        for (int length = 1; length <= MaxNoiseWords; length++)
            if (words.Select((w, i) => w == words[i % length]).All(same => same)) return false;
        return true;
    }
}
