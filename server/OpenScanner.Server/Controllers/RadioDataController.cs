using Dapper;
using Microsoft.AspNetCore.Mvc;
using OpenScanner.Server.Interfaces;

namespace OpenScanner.Server.Controllers;

/// <summary>Recent radio packet and location reports.</summary>
[ApiController]
[Route("api")]
[ResponseCache(NoStore = true)]
public class RadioDataController(IDatabase db) : ControllerBase
{
    /// <summary>Newest reports first. Radio maps can request just the location reports.</summary>
    [HttpGet("p25-data")]
    public Task<IActionResult> Get(bool gpsOnly = false) => Reports("P25", gpsOnly);

    [HttpGet("dmr-data")]
    public Task<IActionResult> GetDmr(bool gpsOnly = false) => Reports("DMR", gpsOnly);

    private async Task<IActionResult> Reports(string protocol, bool gpsOnly)
    {
        using var conn = db.GetConnection();
        var rows = await conn.QueryAsync("""
            SELECT id, received, frequency, alphaTag, nac, kind, detail, unitId, direction, lat, lon, protocol, colorCode, slot
            FROM p25_data WHERE protocol = @protocol AND (@gpsOnly = 0 OR kind = 'GPS') ORDER BY id DESC LIMIT 500
            """, new { gpsOnly, protocol });
        return Ok(rows);
    }
}
