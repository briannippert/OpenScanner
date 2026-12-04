using Microsoft.AspNetCore.Mvc;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;

namespace OpenScanner.Server.Controllers;

/// <summary>
/// Controller for rebooting the host from the UI.
/// </summary>
[ApiController]
[Route("api/system")]
[Produces("application/json")]
public class PowerController : ControllerBase
{
    private readonly IHostPowerService _power;

    public PowerController(IHostPowerService power)
    {
        _power = power;
    }

    /// <summary>Reports whether the host can be rebooted from here.</summary>
    [HttpGet("power")]
    [ProducesResponseType(typeof(HostPowerStatus), StatusCodes.Status200OK)]
    public IActionResult GetStatus() => Ok(_power.GetStatus());

    /// <summary>
    /// Reboots the host a couple of seconds from now. Returns 202 Accepted, or 409 Conflict
    /// with the reason when rebooting is not supported here (for example a source checkout).
    /// </summary>
    [HttpPost("reboot")]
    [ProducesResponseType(typeof(HostPowerStatus), StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public IActionResult Reboot()
    {
        if (!_power.TryScheduleReboot())
            return Conflict(new { message = _power.GetStatus().Reason ?? "Rebooting is not supported here." });
        return Accepted(_power.GetStatus());
    }
}
