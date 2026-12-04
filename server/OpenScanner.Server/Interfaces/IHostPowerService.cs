using OpenScanner.Server.Models;

namespace OpenScanner.Server.Interfaces;

/// <summary>
/// Reboots the host (the Pi) on request from the UI.
/// </summary>
public interface IHostPowerService
{
    /// <summary>Reports whether a reboot is possible here and whether one is pending.</summary>
    HostPowerStatus GetStatus();

    /// <summary>
    /// Schedules a reboot a moment from now, so the HTTP reply still reaches the browser.
    /// Returns false, doing nothing, when rebooting is not supported here. A second request
    /// while one is pending returns true without scheduling another.
    /// </summary>
    bool TryScheduleReboot();
}
