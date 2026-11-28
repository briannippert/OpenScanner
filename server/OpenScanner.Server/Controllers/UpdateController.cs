using Microsoft.AspNetCore.Mvc;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;

namespace OpenScanner.Server.Controllers;

/// <summary>
/// Controller for the in-UI self-updater: reports update availability and applies updates.
/// </summary>
[ApiController]
[Route("api/update")]
[Produces("application/json")]
public class UpdateController : ControllerBase
{
    private readonly IUpdateService _update;

    public UpdateController(IUpdateService update)
    {
        _update = update;
    }

    /// <summary>Returns the current updater snapshot (state, versions, availability, and log).</summary>
    [HttpGet("status")]
    [ProducesResponseType(typeof(UpdateStatus), StatusCodes.Status200OK)]
    public IActionResult GetStatus() => Ok(_update.GetStatus());

    /// <summary>Forces a check against the latest GitHub release and returns the refreshed snapshot.</summary>
    [HttpPost("check")]
    [ProducesResponseType(typeof(UpdateStatus), StatusCodes.Status200OK)]
    public async Task<IActionResult> Check() => Ok(await _update.CheckAsync(force: true));

    /// <summary>The release train to switch to.</summary>
    public record ChannelRequest(string Channel);

    /// <summary>
    /// Switches the release train to "stable" or "beta" and returns the snapshot after checking
    /// that train. 400 for any other value.
    /// </summary>
    [HttpPost("channel")]
    [ProducesResponseType(typeof(UpdateStatus), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> SetChannel([FromBody] ChannelRequest request)
    {
        var channel = request?.Channel?.Trim().ToLowerInvariant();
        if (channel is not ("stable" or "beta"))
            return BadRequest(new { message = "channel must be \"stable\" or \"beta\"." });
        return Ok(await _update.SetChannelAsync(channel));
    }

    /// <summary>
    /// Starts an update in the background. Returns 202 Accepted, or 409 Conflict if an
    /// update is already running.
    /// </summary>
    [HttpPost("start")]
    [ProducesResponseType(typeof(UpdateStatus), StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public IActionResult Start()
    {
        if (!_update.TryStartUpdate())
            return Conflict(new { message = "An update is already in progress." });
        return Accepted(_update.GetStatus());
    }
}
