using Microsoft.AspNetCore.Mvc;
using OpenScanner.Server.Services.LocalStations;

namespace OpenScanner.Server.Controllers;

[ApiController]
[Route("api/local-stations")]
public class LocalStationsController(LocalStationService stations, GpsStationService gps, AutoConfigureService autoConfigure) : ControllerBase
{
    public record AutoConfigureRequest(string? Zip, bool UseGps, string? ReceiverId);
    [HttpGet("auto-configure")]
    public IActionResult AutoStatus() => Ok(new { autoConfigure.Running, autoConfigure.Status, autoConfigure.EndsAt, autoConfigure.Heard, autoConfigure.Added, autoConfigure.Error });
    [HttpPost("auto-configure")]
    public IActionResult StartAuto(AutoConfigureRequest request) => !autoConfigure.SupportsSdr ? BadRequest("Auto-configuration currently requires an SDR.") : autoConfigure.Start(request.Zip, request.UseGps, request.ReceiverId) ? Accepted() : Conflict("Select an available SDR, or stop the current auto-configuration run.");
    [HttpDelete("auto-configure")]
    public IActionResult CancelAuto() { autoConfigure.Cancel(); return Ok(); }

    [HttpGet("gps-status")]
    public IActionResult GpsStatus() => Ok(new { gps.Status, gps.Count, gps.Error, gps.TemporaryChannels, gps.RadioZone, gps.Revision });

    [HttpGet]
    public async Task<IActionResult> Search([FromQuery] string zip, CancellationToken ct)
    {
        try
        {
            var (lat, lon) = await stations.ZipLocationAsync(zip ?? "", ct);
            return Ok((await stations.FindAsync(lat, lon, ct)).Take(500));
        }
        catch (ArgumentException e) { return BadRequest(e.Message); }
        catch (HttpRequestException) { return StatusCode(503, "The station data source is unavailable. Try again later."); }
    }
}
