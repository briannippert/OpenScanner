using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace OpenScanner.Server.Devices.Dm1701;

/// <summary>
/// Finds the radio. <c>Radio:Dm1701Address</c> names it; otherwise it is worked out from the radio's own USB network
/// adapter: the radio gives the computer 13.x.y.z and is itself 12.x.y.z, with x.y.z its DMR ID.
/// </summary>
public class Dm1701ClientFactory : IDm1701ClientFactory
{
    // A public address in the radio's 13.0.0.0/8. Only used to ask the system for its route; nothing is sent to it.
    private static readonly IPAddress PublicProbe = IPAddress.Parse("13.107.4.50");

    private readonly IConfiguration _configuration;

    /// <summary>Initializes a new instance of the <see cref="Dm1701ClientFactory"/> class.</summary>
    public Dm1701ClientFactory(IConfiguration configuration) => _configuration = configuration;

    /// <inheritdoc />
    public IDm1701Client? Create()
    {
        var address = IPAddress.TryParse(_configuration["Radio:Dm1701Address"], out var configured) ? configured : FindRadio();
        if (address == null) return null;
        if (RoutesInternetToRadio(LocalAddressFor(PublicProbe)))
            throw new InvalidOperationException(
                "This computer sends internet traffic for 13.x addresses to the radio, which could put it on the air. "
                + "See \"The radio's network routes\" in the DM-1701 guide.");
        return new Dm1701Client(address);
    }

    /// <summary>Whether traffic leaving from <paramref name="local"/> goes to the radio.</summary>
    internal static bool RoutesInternetToRadio(IPAddress? local) => local != null && RadioAddressFor(local) != null;

    /// <summary>The address this computer would use to reach another. Connecting a UDP socket sends nothing.</summary>
    private static IPAddress? LocalAddressFor(IPAddress remote)
    {
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect(remote, 9);
            return (socket.LocalEndPoint as IPEndPoint)?.Address;
        }
        catch (SocketException)
        {
            return null;    // no route at all
        }
    }

    private static IPAddress? FindRadio()
    {
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (!IsRadioMac(nic.GetPhysicalAddress())) continue;
            foreach (var info in nic.GetIPProperties().UnicastAddresses)
                if (RadioAddressFor(info.Address) is { } radio) return radio;
        }
        return null;
    }

    /// <summary>The radio's address for the address it gave this computer, or null when it isn't one.</summary>
    internal static IPAddress? RadioAddressFor(IPAddress host)
    {
        if (host.AddressFamily != AddressFamily.InterNetwork) return null;
        var bytes = host.GetAddressBytes();
        if (bytes[0] != 13) return null;
        bytes[0] = 12;
        return new IPAddress(bytes);
    }

    /// <summary>
    /// Whether an adapter is a RadioFoundry radio's: its MAC is 02:44 and a hash of the chip's ID. 13.0.0.0/8 is public
    /// address space, so the address alone doesn't tell.
    /// </summary>
    internal static bool IsRadioMac(PhysicalAddress mac) => mac.GetAddressBytes() is [0x02, 0x44, _, _, _, _];
}
