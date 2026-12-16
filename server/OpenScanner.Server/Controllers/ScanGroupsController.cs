using Dapper;
using Microsoft.AspNetCore.Mvc;
using OpenScanner.Server.Interfaces;

namespace OpenScanner.Server.Controllers;

public class ScanGroup
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public bool Avoid { get; set; }
}
public record ScanGroupInput(string Name, bool Avoid);

[ApiController]
[Route("api/scan-groups")]
public class ScanGroupsController(IDatabase db, IRadioSource radio) : ControllerBase
{
    [HttpGet]
    public async Task<IEnumerable<ScanGroup>> List()
    {
        using var conn = db.GetConnection();
        return await conn.QueryAsync<ScanGroup>("SELECT id, name, avoid FROM scan_groups ORDER BY name, id");
    }

    [HttpPost]
    public async Task<IActionResult> Create(ScanGroupInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Name)) return BadRequest("Name is required.");
        using var conn = db.GetConnection();
        var id = await conn.ExecuteScalarAsync<int>("INSERT INTO scan_groups (name, avoid) VALUES (@Name, @Avoid) RETURNING id", new { Name = input.Name.Trim(), input.Avoid });
        return Ok(new ScanGroup { Id = id, Name = input.Name.Trim(), Avoid = input.Avoid });
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(int id, ScanGroupInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Name)) return BadRequest("Name is required.");
        using var conn = db.GetConnection();
        var count = await conn.ExecuteAsync("UPDATE scan_groups SET name=@Name, avoid=@Avoid WHERE id=@Id", new { Id = id, Name = input.Name.Trim(), input.Avoid });
        if (count == 0) return NotFound();
        if (input.Avoid)
        {
            var channels = await db.GetAllChannelsAsync();
            var held = radio.GetState().ManualHoldFrequency;
            if (held.HasValue && channels.Any(c => c.GroupId == id && Math.Abs(c.Frequency - held.Value) < 0.0001)) radio.ResumeScan();
        }
        radio.ReloadChannels();
        return Ok();
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id)
    {
        using var conn = db.GetConnection();
        using var tx = conn.BeginTransaction();
        var count = await conn.ExecuteAsync("DELETE FROM scan_groups WHERE id=@Id", new { Id = id }, tx);
        if (count == 0) return NotFound();
        await conn.ExecuteAsync("UPDATE channels SET groupId=NULL WHERE groupId=@Id", new { Id = id }, tx);
        await conn.ExecuteAsync("DELETE FROM MutedScanGroups WHERE id=@id", new { id }, tx);
        tx.Commit();
        db.Mutes.Refresh();
        radio.ReloadChannels();
        return Ok();
    }
}
