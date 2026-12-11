using System.Text.Json;

namespace OpenScanner.Server.Devices.Dm1701;

/// <summary>The scan commands OpenScanner uses, as the debug link numbers them.</summary>
public enum Dm1701Scan : byte
{
    /// <summary>Stop, staying on the current channel.</summary>
    Stop = 0,

    /// <summary>Scan the current zone.</summary>
    Zone = 1,

    /// <summary>Skip the current channel until the scan stops.</summary>
    Skip = 5,
}

/// <summary>The radio's status, as its WebSocket sends it when something changes (at most every 250 ms).</summary>
/// <param name="Receiving">Whether the squelch is open or a digital call is playing.</param>
/// <param name="Zone">Zone index.</param>
/// <param name="Position">Position in the zone.</param>
/// <param name="ChannelName">The channel's name on the radio.</param>
/// <param name="RxHz">Receive frequency in Hz.</param>
/// <param name="RssiDbm">Signal level in dBm.</param>
/// <param name="CodeplugEdits">Goes up whenever the radio's channels or zones change.</param>
public record Dm1701Status(bool Receiving, int Zone, int Position, string ChannelName, long RxHz, double RssiDbm, long CodeplugEdits);

/// <summary>
/// A connection to a DM-1701 running RadioFoundry, in USB network mode. Receive only by design: nothing here can press
/// a key or PTT, and nothing reads or writes encryption keys.
/// </summary>
public interface IDm1701Client : IAsyncDisposable
{
    /// <summary>Stable radio-specific USB adapter identity, when available.</summary>
    string? RadioIdentity => null;

    /// <summary>Connects to the radio.</summary>
    Task ConnectAsync(CancellationToken token);

    /// <summary>
    /// Reads messages until the connection ends. <paramref name="onAudio"/> gets 20 ms blocks of 8 kHz mono s16le, sent
    /// only while the radio receives.
    /// </summary>
    Task ReceiveAsync(Action<Dm1701Status> onStatus, Action<byte[]> onAudio, CancellationToken token);

    /// <summary>Turns the receive audio on or off.</summary>
    Task SetAudioAsync(bool on, CancellationToken token);

    /// <summary>Goes to a channel, which ends a scan.</summary>
    Task SelectAsync(int zone, int position, CancellationToken token);

    /// <summary>Controls the radio's own scan.</summary>
    Task ScanAsync(Dm1701Scan command, CancellationToken token);

    /// <summary>Blocks or allows every transmission. Held in the radio's RAM: restarting the radio allows them again.</summary>
    Task BlockTransmitAsync(bool block, CancellationToken token);

    /// <summary>Reads one of the radio's state sections as a flat JSON object.</summary>
    Task<JsonElement> GetViewAsync(string section, CancellationToken token);

    /// <summary>Reads a 4 KB block of the radio's channels and zones.</summary>
    Task<byte[]> ReadBlockAsync(int address, CancellationToken token);

    /// <summary>
    /// Replaces blocks of the radio's channels and zones, all together or none, and checks them. The radio then reads
    /// its channels again; it doesn't restart.
    /// </summary>
    Task WriteBlocksAsync(IReadOnlyDictionary<int, byte[]> blocks, CancellationToken token);

    /// <summary>Reads what makes a channel more than FM or DMR, such as P25; null for a plain one.</summary>
    Task<byte[]?> GetChannelTagAsync(int number, CancellationToken token);

    /// <summary>Sets a channel's tag, or removes it.</summary>
    Task SetChannelTagAsync(int number, byte[]? tag, CancellationToken token);
}

/// <summary>Creates a client for the attached radio.</summary>
public interface IDm1701ClientFactory
{
    /// <summary>A new, unconnected client, or null when no radio in network mode is attached.</summary>
    IDm1701Client? Create();
}
