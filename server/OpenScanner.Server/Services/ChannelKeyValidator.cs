using OpenScanner.Server.Models;

namespace OpenScanner.Server.Services;

/// <summary>
/// Checks the decryption keys in a channel save and fills in the ones the client left out.
/// Clients never see saved keys, so they send entries back without them.
/// </summary>
public static class ChannelKeyValidator
{
    /// <summary>
    /// Merges <paramref name="channel"/>'s keys with the saved channel's, normalizes and validates them.
    /// </summary>
    /// <returns>An error to show the user, or null. Errors never contain a key.</returns>
    public static string? Apply(Channel channel, Channel? stored)
    {
        var types = ChannelKeyTypes.ForMode(channel.Mode);
        if (types.Count == 0)
        {
            channel.EncryptionKeys = null;
            return null;
        }

        if (channel.EncryptionKeys == null)
        {
            // A client that doesn't know about keys: keep them, minus any the mode can't use.
            channel.EncryptionKeys = stored?.EncryptionKeys?
                .Where(k => types.Contains(k.Type) && CheckEntry(k, channel.Mode) == null)
                .ToList();
            return null;
        }

        foreach (var key in channel.EncryptionKeys)
        {
            if (key == null) return "An encryption key entry is empty.";
            key.Type = key.Type?.Trim().ToLowerInvariant() ?? "";
            if (!types.Contains(key.Type)) return $"That encryption key type can't be used on a {channel.Mode} channel.";
            if (key.Type == ChannelKeyTypes.Basic) key.KeyId = 0;

            key.Secret = string.Concat((key.Secret ?? "").Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();
            if (key.Secret.Length == 0)
                key.Secret = stored?.EncryptionKeys?.FirstOrDefault(k => k.Type == key.Type && k.KeyId == key.KeyId)?.Secret;

            if (CheckEntry(key, channel.Mode) is string error) return error;
        }

        if (channel.EncryptionKeys.Count > 1 && channel.EncryptionKeys.Any(k => k.Type == ChannelKeyTypes.Basic))
            return "A Basic Privacy key must be the channel's only key.";

        return CheckOverlaps(channel.EncryptionKeys);
    }

    private static string? CheckEntry(ChannelKey key, string? mode)
    {
        string name = ChannelKeyTypes.Label(key.Type);
        if (key.Type == ChannelKeyTypes.Basic)
        {
            if (!key.HasKey) return $"Enter the {name} key number.";
            if (!key.Secret!.All(char.IsAsciiDigit) || !int.TryParse(key.Secret, out var n) || n is < 1 or > 255)
                return $"A {name} key is a number from 1 to 255.";
            return null;
        }

        bool dmr = string.Equals(mode, "DMR", StringComparison.OrdinalIgnoreCase);
        if (dmr && (key.KeyId is < 1 or > 0xFF)) return "A DMR key ID must be between 1 and FF (hex).";
        if (key.KeyId is < 0 or > 0xFFFF) return "A P25 key ID must be between 0 and FFFF (hex).";

        if (!key.HasKey) return $"Enter the key for {name}, key ID {key.KeyId:X}.";
        int length = ChannelKeyTypes.HexLength(key.Type);
        if (key.Secret!.Length != length || !key.Secret.All(char.IsAsciiHexDigit))
            return $"The {name} key with ID {key.KeyId:X} must be {length} hex digits.";
        // dsd-fme reads a zero key as no key.
        if (key.Secret.All(c => c == '0')) return $"The {name} key with ID {key.KeyId:X} is all zeros.";
        return null;
    }

    /// <summary>
    /// dsd-fme keeps all keys in one table: each 64-bit part of a key with ID n goes at n, n+0x101,
    /// n+0x201 and n+0x301. Two keys whose parts land on the same slot overwrite each other.
    /// </summary>
    private static string? CheckOverlaps(IEnumerable<ChannelKey> keys)
    {
        int[] offsets = [0, 0x101, 0x201, 0x301];
        var owners = new Dictionary<int, int>();
        foreach (var key in keys.Where(k => k.Type != ChannelKeyTypes.Basic))
        {
            int parts = (key.Secret!.Length + 15) / 16;
            foreach (var offset in offsets.Take(parts))
            {
                if (owners.TryAdd(key.KeyId + offset, key.KeyId)) continue;
                int other = owners[key.KeyId + offset];
                return other == key.KeyId
                    ? $"Key ID {key.KeyId:X} is used twice."
                    : $"Key IDs {other:X} and {key.KeyId:X} can't be used on the same channel: the decoder stores them in the same place.";
            }
        }
        return null;
    }
}
