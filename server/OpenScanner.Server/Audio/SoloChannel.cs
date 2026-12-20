using System.Globalization;
using System.Text.Json;
using OpenScanner.Server.Models;

namespace OpenScanner.Server.Audio;

/// <summary>
/// The one channel a listener has chosen to hear. The SDR and DM-1701 copies of a frequency are
/// different channels. Immutable, and compared by value.
/// </summary>
public sealed record SoloChannel
{
    private const double MaxMhz = 100_000;

    /// <summary><see cref="Channel.OnSdr"/> or <see cref="Channel.OnDm1701"/>.</summary>
    public string Receiver { get; }

    /// <summary>The frequency in whole hertz, so that equal channels compare equal.</summary>
    public long Hz { get; }

    private SoloChannel(string receiver, long hz) => (Receiver, Hz) = (receiver, hz);

    /// <summary>Identifies a channel by receiver (null means an SDR) and frequency in MHz.</summary>
    public static SoloChannel Of(string? receiver, double mhz) =>
        new(receiver == Channel.OnDm1701 ? Channel.OnDm1701 : Channel.OnSdr, ToHz(mhz));

    /// <summary>Identifies a channel from the channel list.</summary>
    public static SoloChannel Of(Channel channel) => Of(channel.Receiver, channel.Frequency);

    /// <summary>A frequency in MHz as whole hertz.</summary>
    internal static long ToHz(double mhz) => (long)Math.Round(mhz * 1e6);

    /// <summary>Reads <c>SDR:155.5</c> or <c>DM1701:155.5</c>; null for anything else.</summary>
    public static SoloChannel? Parse(string? value)
    {
        if (value?.Split(':') is not [Channel.OnSdr or Channel.OnDm1701, _] parts) return null;
        return double.TryParse(parts[1], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var mhz)
               && mhz is > 0 and < MaxMhz
            ? Of(parts[0], mhz)
            : null;
    }

    /// <summary>
    /// Reads a client's <c>{"type":"SOLO","channel":"SDR:155.5"}</c>, where a null channel goes
    /// back to the full mix.
    /// </summary>
    /// <returns>False for anything else, which should be ignored.</returns>
    internal static bool TryReadMessage(ReadOnlyMemory<byte> utf8, out SoloChannel? channel)
    {
        channel = null;
        try
        {
            using var doc = JsonDocument.Parse(utf8);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String || type.GetString() != "SOLO" ||
                !root.TryGetProperty("channel", out var value)) return false;
            if (value.ValueKind == JsonValueKind.Null) return true;
            channel = value.ValueKind == JsonValueKind.String ? Parse(value.GetString()) : null;
            return channel != null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return false;
        }
    }
}
