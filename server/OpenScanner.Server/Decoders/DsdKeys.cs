using System.Text;
using System.Text.RegularExpressions;
using OpenScanner.Server.Models;

namespace OpenScanner.Server.Decoders;

/// <summary>
/// Hands a channel's decryption keys to dsd-fme, and keeps them out of the logs.
/// </summary>
/// <remarks>
/// Keys travel in the decoder's environment and dsd-fme reads them through a pipe, so they are
/// never in our command line (which is logged) or on disk. Don't switch to -1 or -H: those take
/// the key as an argument, and each turns off dsd-fme's lookup by key ID.
/// </remarks>
internal static class DsdKeys
{
    private const string KeyListVariable = "OPENSCANNER_KEYS";
    private const string BasicKeyVariable = "OPENSCANNER_BASIC_KEY";

    /// <summary>dsd-fme arguments for the channel's keys, with a leading space; empty without keys.</summary>
    public static string Arguments(Channel channel)
    {
        var keys = Usable(channel);
        if (keys.Count == 0) return "";
        return keys.Any(k => k.Type == ChannelKeyTypes.Basic)
            ? $" -b ${BasicKeyVariable}"
            // bash's own echo, so the keys are in no process's arguments. An empty IFS keeps the line breaks without
            // double quotes, which Windows programs disagree about how to pass on.
            : $" -K <(IFS=; echo ${KeyListVariable})";
    }

    /// <summary>The environment variables <see cref="Arguments"/> refers to.</summary>
    public static IEnumerable<KeyValuePair<string, string>> Environment(Channel channel)
    {
        var keys = Usable(channel);
        if (keys.Count == 0) yield break;

        if (keys.FirstOrDefault(k => k.Type == ChannelKeyTypes.Basic) is { } basic)
        {
            yield return new(BasicKeyVariable, basic.Secret!);
            yield break;
        }

        // dsd-fme's key list: a header row it skips, then the ID and up to four 64-bit parts, in hex.
        var csv = new StringBuilder("id,key1,key2,key3,key4");
        foreach (var key in keys)
            csv.Append('\n').Append(key.KeyId.ToString("X")).Append(',').Append(string.Join(',', Parts(key.Secret!)));
        yield return new(KeyListVariable, csv.ToString());
    }

    private static List<ChannelKey> Usable(Channel channel)
    {
        var types = ChannelKeyTypes.ForMode(channel.Mode);
        return channel.EncryptionKeys?.Where(k => k.HasKey && types.Contains(k.Type)).ToList() ?? [];
    }

    private static IEnumerable<string> Parts(string hex) => hex.Chunk(16).Select(c => new string(c));

    // dsd-fme prints keys when it loads them ("Key [0012] [0011223344556677] [...]") and during
    // calls ("Key: 0011223344", "Key 12"). "KEY ID" is not a key and stays readable.
    private static readonly Regex LoadedKeyRegex =
        new(@"(Key \[[0-9A-Fa-f]+\])(?: \[[0-9A-Fa-f]+\])+", RegexOptions.Compiled);
    // No \b before "Key": it usually follows a colour code, which ends in a letter.
    private static readonly Regex PrintedKeyRegex =
        new(@"(Key(?: Value set to)?[ :=]+)(?:0x)?[0-9A-F]+\b(?:[ :]+[0-9A-F]+\b)*", RegexOptions.Compiled);

    /// <summary>Removes key values from a line of dsd-fme output.</summary>
    public static string Redact(string line, Channel? channel)
    {
        line = LoadedKeyRegex.Replace(line, "$1 [redacted]");
        line = PrintedKeyRegex.Replace(line, "$1[redacted]");

        // In case a dsd-fme build prints a key some other way: match this channel's own.
        if (channel?.EncryptionKeys is { } keys)
        {
            foreach (var key in keys.Where(k => k.HasKey && k.Type != ChannelKeyTypes.Basic))
            {
                foreach (var part in Parts(key.Secret!).Select(p => p.TrimStart('0')).Where(p => p.Length >= 6))
                    line = line.Replace(part, "[redacted]", StringComparison.OrdinalIgnoreCase);
            }
        }
        return line;
    }
}
