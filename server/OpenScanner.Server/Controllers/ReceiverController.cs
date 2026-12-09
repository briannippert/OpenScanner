using Microsoft.AspNetCore.Mvc;
using OpenScanner.Server.Interfaces;

namespace OpenScanner.Server.Controllers;

/// <summary>What the scanner receives with, and the zone it scans when the radio keeps its own channels.</summary>
[ApiController]
[Route("api/receiver")]
[Produces("application/json")]
public class ReceiverController : ControllerBase
{
    private readonly IZoneReceiver? _zones;

    /// <summary>Initializes a new instance of the <see cref="ReceiverController"/> class.</summary>
    public ReceiverController(IRadioSource radio) => _zones = radio as IZoneReceiver;

    /// <summary>Describes the receiver.</summary>
    [HttpGet]
    [ProducesResponseType(typeof(ReceiverInfo), StatusCodes.Status200OK)]
    public ReceiverInfo Get() => _zones == null
        ? new ReceiverInfo("SDR", true, Array.Empty<string>(), null, true)
        : new ReceiverInfo(_zones.ReceiverName, false, _zones.Zones, _zones.CurrentZone, _zones.HasSdr);

    /// <summary>Scans another of the radio's zones. That zone's channels replace the radio's in the channel list.</summary>
    /// <response code="200">The zone is being scanned.</response>
    /// <response code="404">The receiver has no such zone, or isn't connected.</response>
    [HttpPut("zone")]
    [ProducesResponseType(typeof(ReceiverInfo), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> SetZone([FromBody] ZoneRequest request)
    {
        if (_zones == null || !await _zones.SetZoneAsync(request.Zone)) return NotFound();
        return Ok(Get());
    }
}

/// <summary>The receiver and what it can do.</summary>
/// <param name="Name">What to call it.</param>
/// <param name="IsSdr">Whether there are only SDRs, with a channel list edited here.</param>
/// <param name="Zones">The radio's zones; empty for an SDR.</param>
/// <param name="Zone">The zone being scanned, as an index into <paramref name="Zones"/>.</param>
/// <param name="HasSdr">
/// Whether there are SDRs, alone or beside the radio: gain, squelch, monitor and spectrum. With a radio as well, each
/// channel's <c>receiver</c> says which of them listens to it.
/// </param>
public record ReceiverInfo(string Name, bool IsSdr, IReadOnlyList<string> Zones, int? Zone, bool HasSdr);

/// <summary>Request to scan a zone, by its index.</summary>
public record ZoneRequest(int Zone);
