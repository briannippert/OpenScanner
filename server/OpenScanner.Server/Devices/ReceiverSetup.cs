namespace OpenScanner.Server.Devices;

/// <summary>
/// Which kinds of receiver this server runs, from <c>Radio:Provider</c>. With both, each channel belongs to one of them
/// (<see cref="Models.Channel.Receiver"/>). One alone listens to every channel it can.
/// </summary>
/// <param name="Radio">A DM-1701.</param>
/// <param name="Sdr">RTL-SDR dongles, or the simulated radio.</param>
public record ReceiverSetup(bool Radio, bool Sdr)
{
    /// <summary>The <c>Radio:Provider</c> value for a DM-1701 and RTL-SDR dongles together.</summary>
    public const string BothProvider = "DM1701+RTL-SDR";

    /// <summary>Whether a DM-1701 and SDRs share the channel list.</summary>
    public bool Both => Radio && Sdr;

    /// <summary>The setup a <c>Radio:Provider</c> value stands for.</summary>
    public static ReceiverSetup From(string provider) => new(provider is "DM1701" or BothProvider, provider != "DM1701");
}
