using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenScanner.Server.Models;

/// <summary>
/// One voice decryption key on a digital channel, entered by the operator and matched to a
/// call by its algorithm and the key ID sent over the air.
/// </summary>
/// <remarks>
/// The key itself is write-only in the API. Channels are returned by the channel list and are
/// also nested in the scanner state that goes to every WebSocket client and the support
/// package, and the API has no login, so the model never serializes it.
/// </remarks>
public class ChannelKey
{
    /// <summary>The key type: one of <see cref="ChannelKeyTypes"/>.</summary>
    public string Type { get; set; } = string.Empty;

    /// <summary>The key ID sent over the air. Always 0 for Basic Privacy, which has none.</summary>
    public int KeyId { get; set; }

    /// <summary>The key: hex digits, or a decimal key number (1-255) for Basic Privacy. Never serialized.</summary>
    [JsonIgnore]
    public string? Secret { get; set; }

    /// <summary>Accepts the key from API requests. Leave it out to keep the saved key.</summary>
    [JsonPropertyName("key")]
    public string? KeyInput { set => Secret = value; }

    /// <summary>Whether a key is saved for this entry.</summary>
    public bool HasKey => !string.IsNullOrEmpty(Secret);

    private record Stored(string Type, int KeyId, string? Key);

    /// <summary>The database form of a key list, including the keys; null when there are none.</summary>
    internal static string? ToStorage(IReadOnlyCollection<ChannelKey>? keys) =>
        keys is not { Count: > 0 }
            ? null
            : JsonSerializer.Serialize(keys.Select(k => new Stored(k.Type, k.KeyId, k.Secret)));

    /// <summary>Reads <see cref="ToStorage"/>'s output. Unreadable data gives no keys rather than no channels.</summary>
    internal static List<ChannelKey>? FromStorage(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try
        {
            return JsonSerializer.Deserialize<List<Stored>>(json)?
                .Select(s => new ChannelKey { Type = s.Type, KeyId = s.KeyId, Secret = s.Key })
                .ToList();
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>The key types a channel can hold, and what the air interface calls them.</summary>
public static class ChannelKeyTypes
{
    /// <summary>P25 ADP: 40-bit RC4.</summary>
    public const string Adp = "adp";
    /// <summary>P25 DES-OFB.</summary>
    public const string Des = "des";
    /// <summary>AES-128, P25 and DMR.</summary>
    public const string Aes128 = "aes128";
    /// <summary>AES-256, P25 and DMR.</summary>
    public const string Aes256 = "aes256";
    /// <summary>DMR (Motorola) Basic Privacy: a key number, with no key ID on the air.</summary>
    public const string Basic = "basic";
    /// <summary>DMR Enhanced Privacy: 40-bit RC4.</summary>
    public const string Rc4 = "rc4";

    /// <summary>The key types that exist in a mode; empty for analog modes.</summary>
    public static IReadOnlyList<string> ForMode(string? mode) => mode?.ToUpperInvariant() switch
    {
        "P25" => [Adp, Des, Aes128, Aes256],
        "DMR" => [Basic, Rc4, Aes128, Aes256],
        _ => [],
    };

    /// <summary>Hex digits in a key of this type; 0 for Basic Privacy, which uses a key number.</summary>
    public static int HexLength(string type) => type switch
    {
        Adp or Rc4 => 10,
        Des => 16,
        Aes128 => 32,
        Aes256 => 64,
        _ => 0,
    };

    /// <summary>Display name.</summary>
    public static string Label(string type) => type switch
    {
        Adp => "ADP",
        Des => "DES-OFB",
        Aes128 => "AES-128",
        Aes256 => "AES-256",
        Basic => "Basic Privacy",
        Rc4 => "RC4",
        _ => type,
    };
}
