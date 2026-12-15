using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using OpenScanner.Server;
using OpenScanner.Server.Controllers;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;
using System.Text.Json.Nodes;

namespace OpenScanner.Tests;

public class ChannelTransferTests : IDisposable
{
    private readonly string path = Path.Combine(Path.GetTempPath(), $"transfer-{Guid.NewGuid():N}.db");
    private readonly Database db;
    private readonly Mock<IRadioSource> radio = new();
    private readonly ChannelTransferController api;
    public ChannelTransferTests()
    {
        db = new Database(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:DefaultConnection"] = $"Data Source={path}" }).Build(), NullLogger<Database>.Instance);
        api = new ChannelTransferController(db, radio.Object) { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };
    }
    private static Channel Ch(double frequency, string name, string receiver = "SDR") => new(frequency, name, "") { Receiver = receiver };
    [Fact]
    public async Task ImportDefaultsOnlyUnspecifiedP25Demodulation()
    {
        var channels = System.Text.Json.JsonSerializer.Deserialize<List<Channel>>("""
            [
                {"Frequency":155,"AlphaTag":"Default","Mode":"P25"},
                {"Frequency":156,"AlphaTag":"Fixed","Mode":"P25","P25Demodulation":null},
                {"Frequency":157,"AlphaTag":"Simulcast","Mode":"P25","P25Demodulation":"lsm"},
                {"Frequency":158,"AlphaTag":"Analog","Mode":"FM"}
            ]
            """)!;
        Assert.IsType<OkObjectResult>(await api.Import(new(1, "merge", channels)));
        var modes = (await db.GetAllChannelsAsync()).ToDictionary(c => c.AlphaTag, c => c.P25Demodulation);
        Assert.Equal("auto", modes["Default"]);
        Assert.Null(modes["Fixed"]);
        Assert.Equal("lsm", modes["Simulcast"]);
        Assert.Null(modes["Analog"]);
    }

    [Fact]
    public async Task ReplacePreservesRadioAndConflictLeavesEverythingUnchanged()
    {
        await db.AddChannelAsync(Ch(155, "Radio", "DM1701"));
        await db.AddChannelAsync(Ch(156, "Old"));
        Assert.IsType<BadRequestObjectResult>(await api.Import(new(1, "replace", [Ch(155, "Conflict")])));
        Assert.Equal(2, (await db.GetAllChannelsAsync()).Count());
        Assert.IsType<OkObjectResult>(await api.Import(new(1, "replace", [Ch(157, "New")])));
        var channels = (await db.GetAllChannelsAsync()).ToList();
        Assert.Equal(2, channels.Count); Assert.Contains(channels, c => c.AlphaTag == "Radio" && c.IsOnRadio); Assert.Contains(channels, c => c.AlphaTag == "New");
        radio.Verify(r => r.ReloadChannels(), Times.Once);
    }
    [Fact]
    public async Task MergeSkipsExistingAndExportOnlyIncludesKeysWhenRequested()
    {
        var old = Ch(155, "Old"); old.EncryptionKeys = [new ChannelKey { Type = "adp", KeyId = 1, Secret = "1234567890" }];
        await db.AddChannelAsync(old); await db.AddChannelAsync(Ch(159, "Radio", "DM1701"));
        Assert.IsType<OkObjectResult>(await api.Import(new(1, "merge", [Ch(155, "Duplicate"), Ch(156, "New")])));
        Assert.Equal(3, (await db.GetAllChannelsAsync()).Count());
        var without = (JsonObject)Assert.IsType<OkObjectResult>(await api.Export()).Value!;
        Assert.DoesNotContain("1234567890", without.ToJsonString()); Assert.Equal(2, without["channels"]!.AsArray().Count);
        var with = (JsonObject)Assert.IsType<OkObjectResult>(await api.Export(true)).Value!;
        Assert.Contains("1234567890", with.ToJsonString());
    }
    [Fact]
    public async Task GroupsRoundTripWithoutUsingSourceIds()
    {
        var groups = new ScanGroupsController(db, radio.Object);
        await groups.Create(new ScanGroupInput("Dispatch", true));
        var group = Assert.Single(await groups.List());
        var channel = Ch(155, "Fire"); channel.GroupId = group.Id;
        await db.AddChannelAsync(channel);
        var exported = (JsonObject)Assert.IsType<OkObjectResult>(await api.Export()).Value!;
        Assert.Equal("Dispatch", (string?)exported["channels"]![0]!["groupName"]);
        Assert.Null(exported["channels"]![0]!["groupId"]);
        var imported = System.Text.Json.JsonSerializer.Deserialize<ChannelImport>(exported.ToJsonString(), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))! with { Mode = "replace" };
        Assert.IsType<OkObjectResult>(await api.Import(imported));
        var restored = Assert.Single(await db.GetAllChannelsAsync());
        Assert.Equal(group.Id, restored.GroupId);
        Assert.True(restored.GroupAvoid);
        Assert.False(restored.Avoid);
    }
    public void Dispose() { foreach (var suffix in new[] { "", "-wal", "-shm" }) try { File.Delete(path + suffix); } catch (IOException) { } }
}
