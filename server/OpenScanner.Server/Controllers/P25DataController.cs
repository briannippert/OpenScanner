using Dapper;
using Microsoft.AspNetCore.Mvc;
using OpenScanner.Server.Interfaces;

namespace OpenScanner.Server.Controllers;

/// <summary>Recent P25 packet and location reports.</summary>
[ApiController]
[Route("api/p25-data")]
public class P25DataController(IDatabase db) : ControllerBase
{
    /// <summary>Newest reports first. Radio maps can request just the location reports.</summary>
    [HttpGet]
    [ResponseCache(NoStore = true)]
    public async Task<IActionResult> Get(bool gpsOnly = false)
    {
        using var conn = db.GetConnection();
        var rows = await conn.QueryAsync("""
            SELECT id, received, frequency, alphaTag, nac, kind, detail, unitId, direction, lat, lon
            FROM p25_data WHERE @gpsOnly = 0 OR kind = 'GPS' ORDER BY id DESC LIMIT 500
            """, new { gpsOnly });
        return Ok(rows);
    }
}
