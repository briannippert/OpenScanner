using OpenScanner.Server.Models;

namespace OpenScanner.Server.Interfaces;

/// <summary>
/// A receiver that scans zones stored on the radio itself, rather than OpenScanner's own channel list.
/// </summary>
public interface IZoneReceiver
{
    /// <summary>What to call the receiver in the UI.</summary>
    string ReceiverName { get; }

    /// <summary>The radio's zone names, in its own order. Empty until the radio has been read.</summary>
    IReadOnlyList<string> Zones { get; }

    /// <summary>The zone being scanned, as an index into <see cref="Zones"/>, or null before the radio has been read.</summary>
    int? CurrentZone { get; }

    /// <summary>Scans another zone and replaces the channel list with its channels. False when there is no such zone.</summary>
    Task<bool> SetZoneAsync(int index);

    /// <summary>Whether saving a channel changes something kept on the radio, and not just OpenScanner's notes on it.</summary>
    bool ChangesRadio(Channel stored, Channel channel);

    /// <summary>
    /// Saves a channel on the radio and in the channel list. <paramref name="stored"/> is the channel as listed, or null
    /// to add one to the current zone. Returns null, or a message for the user.
    /// </summary>
    Task<string?> SaveChannelAsync(Channel? stored, Channel channel);

    /// <summary>
    /// Takes a channel out of the current zone, and off the radio when no other zone has it. Returns null, or a message
    /// for the user.
    /// </summary>
    Task<string?> DeleteChannelAsync(Channel stored);

    /// <summary>Whether SDRs run beside this receiver, with channels of their own (<see cref="Channel.Receiver"/>).</summary>
    bool HasSdr { get; }

    /// <summary>
    /// Gives a listed channel of an SDR to this receiver. It is added to the current zone if the zone doesn't have it;
    /// otherwise the radio's own settings for it are used. Returns null, or a message for the user.
    /// </summary>
    Task<string?> TakeChannelAsync(Channel channel);

    /// <summary>Lists the zone's channel on this frequency again, after an SDR gave it up. Does nothing if the zone has none.</summary>
    Task RelistAsync(double frequency);
}
