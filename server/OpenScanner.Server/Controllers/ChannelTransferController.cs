using Dapper;
using Microsoft.AspNetCore.Mvc;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;
using OpenScanner.Server.Services;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenScanner.Server.Controllers;

/// <summary>Transfers the SDR channel list without touching the radio's codeplug.</summary>
[ApiController]
[Route("api/channels/transfer")]
public class ChannelTransferController(IDatabase db, IRadioSource radio) : ControllerBase
{
    private bool Available => radio is not IZoneReceiver zone || zone.HasSdr;
    private static bool Same(Channel a, Channel b) => Math.Abs(a.Frequency - b.Frequency) < 0.00005;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Exports all saved SDR channels, optionally including secret keys.</summary>
    [HttpGet]
    public async Task<IActionResult> Export([FromQuery] bool includeKeys = false)
    {
        if (!Available) return BadRequest("SDR channels are not available.");
        Response.Headers.CacheControl = "no-store";
        var rows = new JsonArray();
        foreach (var channel in (await db.GetAllChannelsAsync()).Where(c => !c.IsOnRadio))
        {
            var row = JsonSerializer.SerializeToNode(channel, JsonOptions)!.AsObject();
            row.Remove("id");
            row.Remove("receiver");
            row.Remove("encryptionKeys");
            if (includeKeys && channel.EncryptionKeys is { Count: > 0 })
                row["encryptionKeys"] = JsonSerializer.SerializeToNode(channel.EncryptionKeys.Select(k => new { k.Type, k.KeyId, Key = k.Secret }), JsonOptions);
            rows.Add(row);
        }
        return Ok(new JsonObject { ["version"] = 1, ["channels"] = rows });
    }

    /// <summary>Imports SDR channels in one transaction.</summary>
    [HttpPost]
    public async Task<IActionResult> Import([FromBody] ChannelImport request)
    {
        if (!Available) return BadRequest("SDR channels are not available.");
        if (request.Version != 1 || request.Channels == null || request.Channels.Count == 0)
            return BadRequest("Select a version 1 file containing at least one channel.");
        if (request.Mode is not ("merge" or "replace")) return BadRequest("Choose merge or replace.");
        var incoming = request.Channels;
        for (int i = 0; i < incoming.Count; i++)
        {
            var c = incoming[i];
            if (c == null || !double.IsFinite(c.Frequency) || c.Frequency <= 0 || string.IsNullOrWhiteSpace(c.AlphaTag) || string.IsNullOrWhiteSpace(c.Mode))
                return BadRequest($"Channel {i + 1}: a name, mode and positive frequency are required.");
            if (c.IsOnRadio || (c.Receiver != null && c.Receiver != Channel.OnSdr)) return BadRequest($"Channel {i + 1}: only SDR channels can be imported.");
            c.Id = null; c.Receiver = Channel.OnSdr;
            if (ChannelKeyValidator.Apply(c, null) is string error) return BadRequest($"Channel {i + 1}: {error}");
            if (incoming.Take(i).Any(other => Same(other, c))) return BadRequest($"Channel {i + 1}: duplicate frequency in file.");
        }
        using var conn = db.GetConnection();
        using var tx = conn.BeginTransaction();
        var existing = (await conn.QueryAsync<Channel>(SqlLoader.GetSql("Channels/GetAll.sql"), transaction: tx)).ToList();
        if (incoming.Any(c => existing.Any(e => e.IsOnRadio && Same(c, e))))
            return BadRequest("A frequency belongs to a DM-1701 channel. The import was not applied.");
        var skipped = request.Mode == "merge" ? incoming.Count(c => existing.Any(e => !e.IsOnRadio && Same(c, e))) : 0;
        var add = request.Mode == "merge" ? incoming.Where(c => !existing.Any(e => !e.IsOnRadio && Same(c, e))).ToList() : incoming;
        if (request.Mode == "replace") await conn.ExecuteAsync("DELETE FROM channels WHERE receiver IS NULL OR receiver <> 'DM1701'", transaction: tx);
        foreach (var c in add) await conn.ExecuteScalarAsync<int>(SqlLoader.GetSql("Channels/Insert.sql"), c, tx);
        tx.Commit();
        radio.ReloadChannels();
        return Ok(new { added = add.Count, skipped });
    }
}

/// <summary>A versioned SDR channel import.</summary>
public record ChannelImport(int Version, string Mode, List<Channel> Channels);
