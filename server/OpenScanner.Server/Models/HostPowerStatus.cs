namespace OpenScanner.Server.Models;

/// <summary>
/// Whether this server may reboot the machine it runs on, and how long it has been up, served at
/// <c>GET /api/system/power</c>.
/// </summary>
public record HostPowerStatus
{
    /// <summary>True when a reboot request would be carried out.</summary>
    public bool CanReboot { get; init; }

    /// <summary>Why rebooting is unavailable; null when <see cref="CanReboot"/> is true.</summary>
    public string? Reason { get; init; }

    /// <summary>True once a reboot has been requested and is about to happen.</summary>
    public bool RebootPending { get; init; }

    /// <summary>Seconds since the host booted (not since OpenScanner started).</summary>
    public long UptimeSeconds { get; init; }
}
