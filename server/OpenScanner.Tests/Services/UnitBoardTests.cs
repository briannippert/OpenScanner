using System.Net;
using Dapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using OpenScanner.Server;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;
using OpenScanner.Server.Services;
using Xunit;

namespace OpenScanner.Tests.Services;

/// <summary>Units followed from call to call, against a real database and a stub AI server.</summary>
public sealed class UnitBoardTests : IDisposable
{
    private const string Swagger = """{"paths":{"/transmission":{"post":{}},"/v2/transmission":{"post":{}},"/v2/unit-status":{"post":{}}}}""";
    private const string Dispatch = """{"callType":"medical","service":"fire","summary":"Fall","incidentStatus":"dispatched","location":{"address":"16 Shepherd Ave"}}""";
    private static readonly DateTime Start = new(2026, 12, 20, 14, 0, 0, DateTimeKind.Utc);

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"units-{Guid.NewGuid():N}.db");
    private readonly StubAi _handler = new();
    private readonly Database _db;
    private readonly IncidentAnalysisService _service;

    public UnitBoardTests()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = $"Data Source={_path}",
        }).Build();
        _db = new Database(config, NullLogger<Database>.Instance);
        _db.SetSettingAsync("AiFeaturesEnabled", "true").Wait();
        _db.SetSettingAsync("RemoteTranscriptionUrl", "http://ai.test").Wait();
        _handler.Responses["/swagger/v1/swagger.json"] = (HttpStatusCode.OK, Swagger);
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(_handler, disposeHandler: false));
        _service = new IncidentAnalysisService(new Mock<ITranscriptionService>().Object, _db,
            new RemoteTranscriptionClient(factory.Object, _db, config, NullLogger<RemoteTranscriptionClient>.Instance),
            NullLogger<IncidentAnalysisService>.Instance);
    }

    private async Task<TransmissionInsight> Call(string id, double minute, string insight, string units, string channel = "Salem Fire")
    {
        var log = new CallLog(id, Start.AddMinutes(minute).ToString("o"), 155.8875, channel, "", null, null, id + ".raw", 4, "words of " + id);
        await _db.SaveTransmissionAsync(log);
        _handler.Responses["/v2/transmission"] = (HttpStatusCode.OK, insight);
        _handler.Responses["/v2/unit-status"] = (HttpStatusCode.OK, $$"""{"statuses":[[{{units}}]]}""");
        await _service.AnalyzeAsync(log, CancellationToken.None);
        return (await _db.GetInsightAsync(id))!;
    }

    private static string Unit(string? unit, string status) => $$"""{"unit":{{(unit is null ? "null" : $"\"{unit}\"")}},"status":"{{status}}"}""";

    [Fact]
    public async Task ChatterFromAUnitJoinsItsIncidentAndTheLastUnitClearsIt()
    {
        await Call("c1", 0, Dispatch, Unit("Engine 1", "dispatched") + "," + Unit("Rescue 2", "dispatched"));
        var engine = await Call("c2", 10, "{}", Unit("Engine 1", "available"));
        Assert.Equal(("c1", true, "medical", "Engine 1 available"), (engine.IncidentId, engine.IsIncident, engine.CallType, engine.Summary));
        Assert.Equal("dispatched", engine.IncidentStatus);   // Rescue 2 is still on it

        var rescue = await Call("c3", 40, "{}", Unit("Rescue 2", "at_hospital"));
        Assert.Equal(("c1", "cleared"), (rescue.IncidentId, rescue.IncidentStatus));
    }

    [Fact]
    public async Task AllCompaniesAvailableClearsTheUnitsStillWorking()
    {
        await Call("c1", 0, Dispatch, Unit("Engine 1", "dispatched") + "," + Unit("Rescue 2", "dispatched"));
        var last = await Call("c2", 10, "{}", Unit("Engine 1", "on_scene") + "," + Unit(null, "available"));
        Assert.Equal("c1", last.IncidentId);
        var units = await _db.GetIncidentUnitsAsync(["c1"]);
        Assert.Equal(["Engine 1 on_scene", "Rescue 2 available"], units.Select(u => $"{u.Unit} {u.Status}"));
        Assert.Equal("on_scene", last.IncidentStatus);
    }

    [Fact]
    public async Task AUnitSentElsewhereLeavesItsOldIncident()
    {
        await Call("c1", 0, Dispatch, Unit("Engine 1", "dispatched"));
        var second = await Call("c2", 20, Dispatch.Replace("16 Shepherd Ave", "9 Nowell Ct"), Unit("Engine 1", "en_route"));
        Assert.Equal("c2", second.IncidentId);
        Assert.Equal("available", Assert.Single(await _db.GetIncidentUnitsAsync(["c1"])).Status);
        Assert.Equal("c2", (await Call("c3", 25, "{}", Unit("Engine 1", "available"))).IncidentId);
    }

    [Fact]
    public async Task ANewRunWithoutAnAddressDoesNotJoinTheOldIncident()
    {
        await Call("c1", 0, Dispatch, Unit("Engine 1", "dispatched"));
        Assert.Null((await Call("c2", 20, "{}", Unit("Engine 1", "en_route"))).IncidentId);
    }

    [Theory]
    [InlineData(130, "Salem Fire")]   // not heard from for over two hours
    [InlineData(10, "Windham FD")]    // another department's Engine 1
    public async Task AnOldOrForeignUnitIsNotPlaced(double minute, string channel)
    {
        await Call("c1", 0, Dispatch, Unit("Engine 1", "dispatched"));
        var call = await Call("c2", minute, "{}", Unit("Engine 1", "available"), channel);
        Assert.False(call.IsIncident);
        Assert.Null(call.IncidentId);
    }

    [Fact]
    public async Task PoliceChannelsAreNotAsked()
    {
        await Call("c1", 0, Dispatch, Unit("Car 1", "dispatched"), "Salem Police");
        Assert.False(_handler.Paths.Contains("/v2/unit-status"));
    }

    [Fact]
    public async Task AnalyzingACallAgainDoesNotCountItTwiceAndDeletingItForgetsIt()
    {
        await Call("c1", 0, Dispatch, Unit("Engine 1", "dispatched"));
        await Call("c2", 10, "{}", Unit("Engine 1", "available"));
        using (var conn = _db.GetConnection()) await conn.ExecuteAsync("DELETE FROM transmission_insights WHERE transmissionId='c2'");
        var log = (await _db.GetUnanalyzedAsync(5)).Single();
        await _service.AnalyzeAsync(log, CancellationToken.None);
        Assert.Equal("c1", (await _db.GetInsightAsync("c2"))!.IncidentId);
        using var check = _db.GetConnection();
        Assert.Equal(2, check.ExecuteScalar<int>("SELECT COUNT(*) FROM unit_statuses"));
        await _db.DeleteTransmissionAsync("c2");
        Assert.Equal(1, check.ExecuteScalar<int>("SELECT COUNT(*) FROM unit_statuses"));
    }

    private const string Placeless = """{"callType":"medical","service":"fire","summary":"EMD pending","location":{}}""";
    private static string Explaining(string ids) => Dispatch.Replace("\"callType\"", $"\"earlierCallIds\":[{ids}],\"callType\"");

    [Fact]
    public async Task ACallThatSaysWhereTakesInTheOneBeforeIt()
    {
        await Call("c1", 0, Placeless, Unit("Rescue 2", "dispatched"));
        var told = new List<(string, string?)>();
        _service.OnInsightReady += log => told.Add((log.Id, log.Insight?.IncidentId));
        var dispatch = await Call("c2", 1, Explaining("\"c1\",\"gone\""), Unit("Rescue 2", "dispatched") + "," + Unit("Engine 1", "dispatched"));

        Assert.Equal("c2", dispatch.IncidentId);
        Assert.Equal("c2", (await _db.GetInsightAsync("c1"))!.IncidentId);
        Assert.Equal([("c2", "c2"), ("c1", "c2")], told);   // an open page moves the earlier call too
        Assert.Equal(["Engine 1 dispatched", "Rescue 2 dispatched"], (await _db.GetIncidentUnitsAsync(["c2"])).Select(u => $"{u.Unit} {u.Status}").Order());
        Assert.Empty(await _db.GetIncidentUnitsAsync(["c1"]));
        Assert.Equal("c2", (await Call("c3", 9, "{}", Unit("Rescue 2", "on_scene"))).IncidentId);
    }

    [Fact]
    public async Task AnEarlierCallThatIsPlacedOrHasCompanyStays()
    {
        await Call("c1", 0, Placeless, Unit("Rescue 2", "dispatched"));
        await Call("c2", 1, "{}", Unit("Rescue 2", "on_scene"));   // joins c1
        await Call("p1", 1, Dispatch.Replace("16 Shepherd Ave", "9 Nowell Ct"), "");
        await Call("x1", 1, "{}", "");
        await Call("c3", 2, Explaining("\"c1\",\"p1\",\"x1\""), Unit("Engine 1", "dispatched"));
        Assert.Equal("c1", (await _db.GetInsightAsync("c1"))!.IncidentId);
        Assert.NotEqual("c3", (await _db.GetInsightAsync("p1"))!.IncidentId);
        Assert.False((await _db.GetInsightAsync("x1"))!.IsIncident);
    }

    [Theory]
    [InlineData(false, "cleared")]
    [InlineData(true, "on_scene")]    // police may still be there
    public async Task SummariesCarryTheUnits(bool police, string status)
    {
        await Call("c1", 0, Dispatch, Unit("Engine 1", "dispatched"));
        await _db.SaveIncidentSummaryAsync(new IncidentSummary { IncidentId = "c1", Status = "on_scene", UpdatedAt = "now" });
        await _db.SaveInsightAsync(new TransmissionInsight { TransmissionId = "p1", AnalyzedAt = "now", IsIncident = true, CallType = "medical", Service = police ? "police" : "fire", IncidentId = "c1" });
        await Call("c2", 9, "{}", Unit("Engine 1", "available"));
        var summary = (await _db.GetIncidentSummariesAsync(["c1"]))["c1"];
        Assert.Equal(new IncidentUnit("Engine 1", "available", Start.AddMinutes(9).ToString("o")), Assert.Single(summary.UnitStatuses));
        Assert.Equal(status, summary.Status);
    }

    public void Dispose()
    {
        _service.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.Delete(_path);
    }

    private sealed class StubAi : HttpMessageHandler
    {
        public Dictionary<string, (HttpStatusCode Status, string Body)> Responses { get; } = new();
        public List<string> Paths { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            Paths.Add(path);
            var (status, body) = Responses.GetValueOrDefault(path, (HttpStatusCode.NotFound, "{}"));
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") });
        }
    }
}
