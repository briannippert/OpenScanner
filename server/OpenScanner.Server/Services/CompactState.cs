using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using OpenScanner.Server.Models;

namespace OpenScanner.Server.Services;

/// <summary>What a control client wants to hear about the scanner's state, from <c>/ws/control?state=</c>.</summary>
public enum StateUpdates
{
    /// <summary>Everything, with each channel's settings in every update. The default, for clients that don't ask.</summary>
    Full,

    /// <summary>Saved channels are named by ID only; the client has their settings from <c>GET /api/channels</c>.</summary>
    Compact,

    /// <summary>No state, only calls, events and the like.</summary>
    None,
}

/// <summary>
/// The JSON form of a compact state update. A channel's settings are most of an update and hardly ever
/// change, yet were sent for every scanned channel up to ten times a second.
/// </summary>
internal static class CompactState
{
    public static StateUpdates Parse(string? query) => query switch
    {
        "compact" => StateUpdates.Compact,
        "none" => StateUpdates.None,
        _ => StateUpdates.Full,
    };

    public static JsonSerializerOptions Options(JsonSerializerOptions full) => new(full)
    {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { Shrink } },
    };

    /// <summary>Whether a client can look the channel up. A followed trunked call's channel is made up for that call.</summary>
    private static bool IsSaved(Channel channel) => channel.Id != null && channel.TrunkSystem == null;

    private static void Shrink(JsonTypeInfo type)
    {
        if (type.Type != typeof(ParallelChannelState)) return;

        foreach (var property in type.Properties)
        {
            if (property.PropertyType == typeof(Channel))
                property.ShouldSerialize = (_, value) => value is Channel channel && !IsSaved(channel);
            // Clients read a missing currentSignalDb as "this server doesn't measure it", and null as "no reading".
            else if (!property.Name.Equals(nameof(ParallelChannelState.CurrentSignalDb), StringComparison.OrdinalIgnoreCase))
                property.ShouldSerialize = (_, value) => value != null;
        }

        var id = type.CreateJsonPropertyInfo(typeof(int?), "channelId");
        id.Get = state => ((ParallelChannelState)state).Channel is var channel && IsSaved(channel) ? channel.Id : null;
        id.ShouldSerialize = (_, value) => value != null;
        type.Properties.Add(id);
    }
}
