using Dapper;
using Microsoft.AspNetCore.Mvc;
using OpenScanner.Server.Interfaces;

namespace OpenScanner.Server.Controllers;

[ApiController, Route("api")]
public class MutesController(IDatabase db) : ControllerBase
{
    public record Toggle(bool Muted);
    public record GroupToggle(string Tag, bool Muted);

    [HttpGet("scanner/mutes")]
    public IActionResult Get()
    {
        var state = db.Mutes.Current;
        using var conn = db.GetConnection();
        var scanGroups = conn.Query("SELECT id, name, EXISTS(SELECT 1 FROM MutedScanGroups m WHERE m.id=g.id) AS muted FROM scan_groups g ORDER BY name");
        return Ok(new { state.Groups, state.ChannelIds, scanGroups });
    }

    [HttpPut("channels/{id:int}/mute")]
    public IActionResult Channel(int id, Toggle request)
    {
        using var conn = db.GetConnection();
        if (conn.Execute("UPDATE channels SET muted=@Muted WHERE id=@id", new { id, request.Muted }) == 0)
            return NotFound();
        db.Mutes.Refresh();
        return Get();
    }

    [HttpPut("scanner/mutes/group")]
    public IActionResult Group(GroupToggle request)
    {
        if (string.IsNullOrWhiteSpace(request.Tag)) return BadRequest();
        using var conn = db.GetConnection();
        conn.Execute(request.Muted ? "INSERT OR IGNORE INTO MutedGroups(tag) VALUES (@tag)"
            : "DELETE FROM MutedGroups WHERE tag=@tag", new { tag = request.Tag.Trim().ToUpperInvariant() });
        db.Mutes.Refresh();
        return Get();
    }

    [HttpPut("scan-groups/{id:int}/mute")]
    public IActionResult ScanGroup(int id, Toggle request)
    {
        using var conn = db.GetConnection();
        if (conn.ExecuteScalar<int>("SELECT COUNT(*) FROM scan_groups WHERE id=@id", new { id }) == 0)
            return NotFound();
        conn.Execute(request.Muted ? "INSERT OR IGNORE INTO MutedScanGroups(id) VALUES (@id)"
            : "DELETE FROM MutedScanGroups WHERE id=@id", new { id });
        db.Mutes.Refresh();
        return Get();
    }

    [HttpDelete("scanner/mutes")]
    public async Task<IActionResult> Clear()
    {
        await Devices.Dm1701.Dm1701ChannelSync.ClearSavedMutesAsync(db);
        using var conn = db.GetConnection();
        using var tx = conn.BeginTransaction();
        conn.Execute("UPDATE channels SET muted=0 WHERE muted=1; DELETE FROM MutedGroups; DELETE FROM MutedScanGroups", transaction: tx);
        tx.Commit();
        db.Mutes.Refresh();
        return Get();
    }
}
