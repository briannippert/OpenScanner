using Microsoft.Extensions.Time.Testing;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Moq;
using OpenScanner.Server.Models;
using OpenScanner.Server.Services;
using Xunit;

namespace OpenScanner.Tests.Services;

/// <summary>
/// <c>/v2/incident/summary</c>: once an incident's calls go quiet, its most recent calls are sent
/// trimmed to the server's limits and the headline, summary and timeline are stored as returned.
/// Servers without the endpoint are left alone.
/// </summary>
public partial class IncidentAnalysisServiceTests
{
    private const string SwaggerWithSummary = """{"paths":{"/transcribe":{"post":{}},"/transmission":{"post":{}},"/v2/transmission":{"post":{}},"/v2/incident/summary":{"post":{}}}}""";

    private const string SummaryResponse = """
        {"headline":"Alarm at 16 Shepherd Ave","summary":"Engine 1 was sent to a smoke detector at 16 Shepherd Ave. Engine 1 arrived and found nothing showing.",
         "callType":"alarm","status":"on_scene","units":["Engine 1"],
         "timeline":[{"callId":"c1","time":"2026-11-28T14:01:00Z","unit":"Engine 1","event":"Dispatched to a smoke detector activation"},
                     {"callId":"c2","time":"2026-11-28T14:05:00Z","unit":"Engine 1","event":"On scene, nothing showing"}],
         "omitted":1}
        """;

    private static readonly DateTime IncidentStart = new(2026, 11, 28, 14, 1, 0, DateTimeKind.Utc);

    private static IncidentCallRow IncidentRow(string id, int minute, string text = "Engine 1 on scene", string? status = "on_scene") => new()
    {
        Id = id, Timestamp = IncidentStart.AddMinutes(minute).ToString("o"), Frequency = 155.8875, AlphaTag = "Salem Fire",
        Transcription = text, SourceID = 1201, TargetID = 3, CallType = "alarm", Service = "fire",
        Summary = "Alarm at 16 Shepherd Ave", IncidentStatus = status, Address = "16 Shepherd Ave",
    };

    private static IncidentSummaryCall SummaryCall(string id, int minute, string text = "Engine 1 on scene") =>
        new() { Id = id, Text = text, Timestamp = IncidentStart.AddMinutes(minute).ToString("o") };

    private static JsonArray Calls(JsonObject request) => (JsonArray)request["calls"]!;

    private IncidentAnalysisService SummaryService(params IncidentCallRow[] rows)
    {
        var service = CreateService(out _);
        _handler.Responses["/swagger/v1/swagger.json"] = (HttpStatusCode.OK, SwaggerWithSummary);
        _handler.Responses["/v2/incident/summary"] = (HttpStatusCode.OK, SummaryResponse);
        _db.Setup(d => d.GetIncidentCallsAsync("c1", IncidentSummaryService.MaxCalls)).ReturnsAsync(rows);
        _db.Setup(d => d.GetAliasesAsync()).ReturnsAsync(new[]
        {
            new RadioAlias { Kind = "SRC", Value = 1201, Name = "Engine 1", AlphaTag = "Salem Fire", Frequency = 155.8875 },
            new RadioAlias { Kind = "TG", Value = 3, Name = "Fireground", AlphaTag = "Salem Fire", Frequency = 155.8875 },
            new RadioAlias { Kind = "SRC", Value = 1201, Name = "Car 9", AlphaTag = "Salem PD", Frequency = 154.43 },
        });
        return service;
    }

    // ---- Request building ----

    [Theory]
    [InlineData("fire", "fire")]
    [InlineData("police", null)]     // both services are on it, so either side's call type may fit
    public async Task Summarize_SendsTheServiceOnlyWhenTheCallsAgree(string second, string? sent)
    {
        var other = IncidentRow("c1", 0, "Unconscious female");
        other.Service = second;
        var service = SummaryService(IncidentRow("c2", 4), other);

        await service.Summaries.SummarizeAsync("c1", CancellationToken.None);

        var body = JsonDocument.Parse(_handler.Bodies["/v2/incident/summary"]).RootElement;
        Assert.Equal(sent, body.GetProperty("service").GetString());
    }

    [Fact]
    public void BuildSummaryRequest_SendsCallsOldestFirstWithTheirAnalysis()
    {
        var row = IncidentRow("c2", 4);
        row.MatchedAddress = "16 SHEPHERD AVE, SALEM, NH";
        var call = IncidentSummaryService.ToCall(row, new[]
        {
            new RadioAlias { Kind = "SRC", Value = 1201, Name = "Engine 1", AlphaTag = "Salem Fire", Frequency = 155.8875 },
        });
        var request = RemoteTranscriptionClient.BuildIncidentSummaryRequest("fire", new[] { call, SummaryCall("c1", 0, "Fire alarm to Engine 1") })!;

        Assert.Equal("fire", request["service"]!.GetValue<string>());
        var calls = Calls(request);
        Assert.Equal(new[] { "c1", "c2" }, calls.Select(c => c!["id"]!.GetValue<string>()));
        var c2 = calls[1]!;
        Assert.Equal("Engine 1", c2["sourceAlias"]!.GetValue<string>());
        Assert.Equal(1201, c2["sourceId"]!.GetValue<int>());
        Assert.Equal("alarm", c2["callType"]!.GetValue<string>());
        Assert.Equal("on_scene", c2["incidentStatus"]!.GetValue<string>());
        Assert.Equal("16 Shepherd Ave", c2["address"]!.GetValue<string>());
        Assert.Equal("16 SHEPHERD AVE, SALEM, NH", c2["matchedAddress"]!.GetValue<string>());
        Assert.Equal(IncidentStart.AddMinutes(4).ToString("o"), c2["timestamp"]!.GetValue<string>());
    }

    [Fact]
    public void BuildSummaryRequest_KeepsTheFirstTwoAndTheMostRecentCallsWithUniqueIds()
    {
        var calls = Enumerable.Range(0, 25).Select(i => SummaryCall($"c{i}", i)).ToList();
        calls.Add(SummaryCall("c24", 30, "a duplicate id"));
        calls.Add(SummaryCall(new string('x', 101), 31));           // too long to send, and not cut
        calls.Add(SummaryCall("blank", 32, "   "));

        var sent = Calls(RemoteTranscriptionClient.BuildIncidentSummaryRequest(null, calls)!);

        Assert.Equal(20, sent.Count);
        Assert.Equal(new[] { "c0", "c1", "c7" }, sent.Take(3).Select(c => c!["id"]!.GetValue<string>()));
        Assert.Equal("c24", sent[^1]!["id"]!.GetValue<string>());
        Assert.Equal("Engine 1 on scene", sent[^1]!["text"]!.GetValue<string>());   // the first c24 was kept
        Assert.Equal(20, sent.Select(c => c!["id"]!.GetValue<string>()).Distinct().Count());
    }

    [Fact]
    public void BuildSummaryRequest_TrimsTextTo2000EachAnd8000InTotal()
    {
        var calls = Enumerable.Range(0, 6).Select(i => SummaryCall($"c{i}", i, new string('a', 2500))).ToList();

        var sent = Calls(RemoteTranscriptionClient.BuildIncidentSummaryRequest("fire", calls)!);

        Assert.All(sent, c => Assert.Equal(2000, c!["text"]!.GetValue<string>().Length));
        // 4 x 2,000 fits; the two in the middle are dropped.
        Assert.Equal(new[] { "c0", "c1", "c4", "c5" }, sent.Select(c => c!["id"]!.GetValue<string>()));
    }

    [Fact]
    public void BuildSummaryRequest_TrimsShortFieldsAndDropsUnknownValues()
    {
        var call = SummaryCall("c1", 0, "Engine 1\u0007 on scene\r\n") with
        {
            SourceAlias = new string('s', 150),
            TalkgroupAlias = new string('t', 150),
            CallType = new string('k', 150),
            Summary = new string('m', 700),
            Address = new string('d', 300),
            IncidentStatus = "investigating",
        };

        var sent = Calls(RemoteTranscriptionClient.BuildIncidentSummaryRequest("ems", new[] { call })!)[0]!;
        Assert.Equal("Engine 1  on scene", sent["text"]!.GetValue<string>());
        Assert.Equal(100, sent["sourceAlias"]!.GetValue<string>().Length);
        Assert.Equal(100, sent["talkgroupAlias"]!.GetValue<string>().Length);
        Assert.Equal(100, sent["callType"]!.GetValue<string>().Length);
        Assert.Equal(500, sent["summary"]!.GetValue<string>().Length);
        Assert.Equal(200, sent["address"]!.GetValue<string>().Length);
        Assert.Null(sent["incidentStatus"]);
        Assert.Null(RemoteTranscriptionClient.BuildIncidentSummaryRequest("ems", new[] { call })!["service"]);
    }

    [Fact]
    public void BuildSummaryRequest_NullWhenNoCallHasText() =>
        Assert.Null(RemoteTranscriptionClient.BuildIncidentSummaryRequest("fire", new[] { SummaryCall("c1", 0, " ") }));

    [Fact]
    public void ParseIncidentSummary_KeepsTheServersTextAsIs()
    {
        var json = JsonDocument.Parse("""
            {"headline":"  Alarm at 16 Shepherd Ave ","summary":"Engine 1 on scene.","callType":"alarm","status":"guessing",
             "units":["Engine 1",""],"timeline":[{"callId":"c1","time":null,"unit":null,"event":"Dispatched"},{"callId":"c2","event":""}],"omitted":2}
            """).RootElement;

        var summary = RemoteTranscriptionClient.ParseIncidentSummary(json)!;

        Assert.Equal("  Alarm at 16 Shepherd Ave ", summary.Headline);
        Assert.Equal("Engine 1 on scene.", summary.Summary);
        Assert.Null(summary.Status);
        Assert.Equal(new[] { "Engine 1" }, summary.Units);
        Assert.Equal("Dispatched", Assert.Single(summary.Timeline).Event);
        Assert.Equal(2, summary.Omitted);
        Assert.Null(RemoteTranscriptionClient.ParseIncidentSummary(JsonDocument.Parse("{}").RootElement));
    }

    // ---- Summarizing an incident ----

    [Fact]
    public async Task Summarize_StoresAndRaisesTheServersSummary()
    {
        var service = SummaryService(IncidentRow("c2", 4), IncidentRow("c1", 0, "Fire alarm to Engine 1", "dispatched"));
        IncidentSummary? saved = null, raised = null;
        _db.Setup(d => d.SaveIncidentSummaryAsync(It.IsAny<IncidentSummary>())).Callback<IncidentSummary>(s => saved = s).Returns(Task.CompletedTask);
        service.Summaries.OnSummaryReady += s => raised = s;

        var summary = await service.Summaries.SummarizeAsync("c1", CancellationToken.None);

        Assert.NotNull(summary);
        Assert.Same(summary, saved);
        Assert.Same(summary, raised);
        Assert.Equal("c1", summary!.IncidentId);
        Assert.Equal("Alarm at 16 Shepherd Ave", summary.Headline);
        Assert.Equal("on_scene", summary.Status);
        Assert.Equal(2, summary.Timeline.Count);
        Assert.Equal(2, summary.CallCount);
        Assert.Equal(1, summary.Omitted);

        var body = JsonDocument.Parse(_handler.Bodies["/v2/incident/summary"]).RootElement;
        Assert.Equal("fire", body.GetProperty("service").GetString());
        var calls = body.GetProperty("calls").EnumerateArray().ToList();
        Assert.Equal(new[] { "c1", "c2" }, calls.Select(c => c.GetProperty("id").GetString()));
        // Named from the call's own channel, not another channel's alias for the same radio ID.
        Assert.Equal("Engine 1", calls[0].GetProperty("sourceAlias").GetString());
        Assert.Equal("Fireground", calls[0].GetProperty("talkgroupAlias").GetString());
        Assert.Equal("dispatched", calls[0].GetProperty("incidentStatus").GetString());
    }

    [Fact]
    public async Task Summarize_SkipsAnIncidentWithOneCall()
    {
        var service = SummaryService(IncidentRow("c1", 0));
        Assert.Null(await service.Summaries.SummarizeAsync("c1", CancellationToken.None));
        Assert.DoesNotContain("/v2/incident/summary", _handler.Paths);
    }

    [Fact]
    public async Task Summarize_SkipsServersWithoutTheEndpoint()
    {
        var service = SummaryService(IncidentRow("c2", 4), IncidentRow("c1", 0));
        _handler.Responses["/swagger/v1/swagger.json"] = (HttpStatusCode.OK, SwaggerWithV2);

        Assert.Null(await service.Summaries.SummarizeAsync("c1", CancellationToken.None));
        Assert.DoesNotContain("/v2/incident/summary", _handler.Paths);
        _db.Verify(d => d.GetIncidentCallsAsync(It.IsAny<string>(), It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task Summarize_ServerErrorStoresNothing()
    {
        var service = SummaryService(IncidentRow("c2", 4), IncidentRow("c1", 0));
        _handler.Responses["/v2/incident/summary"] = (HttpStatusCode.BadRequest, """{"error":"calls[0].text is too long"}""");

        Assert.Null(await service.Summaries.SummarizeAsync("c1", CancellationToken.None));
        _db.Verify(d => d.SaveIncidentSummaryAsync(It.IsAny<IncidentSummary>()), Times.Never);
    }

    // ---- Debounce ----

    private static async Task WaitUntil(Func<bool> condition, int timeoutMs = 3000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition() && DateTime.UtcNow < until) await Task.Delay(20);
    }

    [Fact]
    public async Task Schedule_SummarizesOnceAfterTheIncidentGoesQuiet()
    {
        var service = SummaryService(IncidentRow("c2", 4), IncidentRow("c1", 0));
        var saves = 0;
        _db.Setup(d => d.SaveIncidentSummaryAsync(It.IsAny<IncidentSummary>())).Callback(() => Interlocked.Increment(ref saves)).Returns(Task.CompletedTask);
        // A fake clock: the countdown only moves when the test advances it, so a slow machine
        // cannot let it expire between steps.
        var time = new FakeTimeProvider();
        service.Summaries.Time = time;
        service.Summaries.Debounce = TimeSpan.FromSeconds(30);

        service.Summaries.Schedule("c1");
        time.Advance(TimeSpan.FromSeconds(20));
        service.Summaries.Schedule("c1");       // a new call restarts the countdown
        time.Advance(TimeSpan.FromSeconds(20)); // 40 s after the first call, 20 s after the last
        await Task.Delay(100);                  // room for a wrongly expired timer to run
        Assert.Equal(0, Volatile.Read(ref saves));
        Assert.Equal(1, service.Summaries.PendingCount);

        time.Advance(TimeSpan.FromSeconds(10)); // 30 s after the last call
        await WaitUntil(() => Volatile.Read(ref saves) > 0);
        time.Advance(TimeSpan.FromMinutes(5));
        await Task.Delay(100);
        Assert.Equal(1, saves);
        Assert.Equal(1, _handler.Paths.Count(p => p == "/v2/incident/summary"));
        Assert.Equal(0, service.Summaries.PendingCount);
    }

    [Fact]
    public async Task Analyze_ACallJoiningAnIncidentSchedulesItsSummary()
    {
        // A linked follow-up without coordinates joins incident c1 and triggers its summary.
        _db.Setup(d => d.GetInsightAsync("h2")).ReturnsAsync(new TransmissionInsight { TransmissionId = "h2", IncidentId = "c1" });
        var service = V2ServiceWithHistory();
        _handler.Responses["/swagger/v1/swagger.json"] = (HttpStatusCode.OK, SwaggerWithSummary);
        _handler.Responses["/v2/incident/summary"] = (HttpStatusCode.OK, SummaryResponse);
        _db.Setup(d => d.GetIncidentCallsAsync("c1", IncidentSummaryService.MaxCalls)).ReturnsAsync(new[] { IncidentRow("tx1", 4), IncidentRow("c1", 0) });
        var done = new TaskCompletionSource<IncidentSummary>();
        service.Summaries.OnSummaryReady += s => done.TrySetResult(s);
        service.Summaries.Debounce = TimeSpan.FromMilliseconds(50);

        await service.AnalyzeAsync(V2Log(), CancellationToken.None);

        var summary = await done.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal("c1", summary.IncidentId);
    }

    [Fact]
    public async Task Analyze_RoutineCallSchedulesNothing()
    {
        var service = CreateService(out _);
        _handler.Responses["/swagger/v1/swagger.json"] = (HttpStatusCode.OK, SwaggerWithTransmission);
        _handler.Responses["/transmission"] = (HttpStatusCode.OK, "{}");

        await service.AnalyzeAsync(Log("Engine 2 returning to quarters"), CancellationToken.None);

        Assert.Equal(0, service.Summaries.PendingCount);
    }
}
