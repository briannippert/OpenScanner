using System.Net;
using System.Text.Json;
using Moq;
using OpenScanner.Server.Models;
using OpenScanner.Server.Services;
using Xunit;

namespace OpenScanner.Tests.Services;

/// <summary>
/// <c>/v2/transmission</c>: the call is sent with the channel's recent calls and radio aliases,
/// trimmed to the server's limits, and a linked follow-up joins the related call's incident.
/// Servers that don't advertise v2 keep getting v1.
/// </summary>
public partial class IncidentAnalysisServiceTests
{
    private const string SwaggerWithV2 = """{"paths":{"/transcribe":{"post":{}},"/transmission":{"post":{}},"/v2/transmission":{"post":{}}}}""";

    private const string OnSceneResponse = """
        {"callType":"alarm","service":"fire","summary":"Engine 1 on scene at the alarm at 16 Shepherd Ave","incidentStatus":"on_scene",
         "location":{"address":null,"houseNumber":null,"street":null,"city":null,"crossStreet":null,"placeName":null,"geocode":null},
         "relatedCallId":"h2","locationSource":null}
        """;

    private static readonly DateTime CallTime = new(2026, 11, 28, 14, 5, 12, DateTimeKind.Utc);

    private static CallLog V2Log(string text = "Engine 1 on scene, nothing showing") =>
        new("tx1", CallTime.ToString("o"), 154.43, "Salem FD", "Fire dispatch", null, null, "tx1.raw", 4, text,
            sourceID: 1201, targetID: 3, speakerChain: "1201 → 1");

    private static ChannelHistoryCall Row(string id, DateTime when, string? text, int? src = 1, string? callType = null, string? summary = null) => new()
    {
        Id = id, Timestamp = when.ToString("o"), Transcription = text, SourceID = src, TargetID = 3, CallType = callType, Summary = summary,
    };

    private JsonElement V2Body() => JsonDocument.Parse(_handler.Bodies["/v2/transmission"]).RootElement;

    private static TransmissionV2Call Call(string text, DateTime? when = null, string? id = null) =>
        new() { Id = id, Text = text, Timestamp = (when ?? CallTime).ToString("o") };

    // ---- Capability probe and fallback ----

    [Fact]
    public async Task HasTransmissionV2Route_TrueOnlyWhenSwaggerListsIt()
    {
        CreateService(out var remote);
        _handler.Responses["/swagger/v1/swagger.json"] = (HttpStatusCode.OK, SwaggerWithV2);
        Assert.True(await remote.HasTransmissionV2RouteAsync(Url));
        Assert.True(await remote.HasTransmissionRouteAsync(Url));

        _handler.Responses["/swagger/v1/swagger.json"] = (HttpStatusCode.OK, SwaggerWithTransmission);
        Assert.False(await remote.HasTransmissionV2RouteAsync("http://other.test"));
        Assert.True(await remote.HasTransmissionRouteAsync("http://other.test"));
    }

    [Fact]
    public async Task Analyze_UsesV1WhenTheServerHasNoV2()
    {
        var service = CreateService(out _);
        _handler.Responses["/swagger/v1/swagger.json"] = (HttpStatusCode.OK, SwaggerWithTransmission);
        _handler.Responses["/transmission"] = (HttpStatusCode.OK, FireResponse);

        var insight = await service.AnalyzeAsync(V2Log(), CancellationToken.None);

        Assert.NotNull(insight);
        Assert.Contains("/transmission", _handler.Paths);
        Assert.DoesNotContain("/v2/transmission", _handler.Paths);
        // The v1 body is unchanged: no history or radio IDs.
        var body = JsonDocument.Parse(_handler.Bodies["/transmission"]).RootElement;
        Assert.False(body.TryGetProperty("history", out _));
        Assert.False(body.TryGetProperty("transmission", out _));
        _db.Verify(d => d.GetChannelHistoryAsync(It.IsAny<string>(), It.IsAny<double>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<string>(), It.IsAny<int>()), Times.Never);
    }

    // ---- Request built from the call log ----

    [Fact]
    public async Task Analyze_V2SendsTheCallItsAliasesAndChannelHistoryOldestFirst()
    {
        _db.Setup(d => d.GetAliasesAsync()).ReturnsAsync(new[]
        {
            new RadioAlias { Kind = "SRC", Value = 1201, Name = "Engine 1", AlphaTag = "Salem FD", Frequency = 154.43 },
            new RadioAlias { Kind = "SRC", Value = 1, Name = "Dispatch", AlphaTag = "Salem FD", Frequency = 154.43 },
            new RadioAlias { Kind = "TG", Value = 3, Name = "Fire Ops", AlphaTag = "Salem FD", Frequency = 154.43 },
            // Same ID on another channel: must not be used.
            new RadioAlias { Kind = "SRC", Value = 1201, Name = "Wrong", AlphaTag = "Salem PD", Frequency = 155.0 },
        });
        string? since = null, until = null;
        _db.Setup(d => d.GetChannelHistoryAsync("Salem FD", 154.43, It.IsAny<string>(), It.IsAny<string>(), "tx1",
                IncidentAnalysisService.HistoryCandidates))
            .Callback<string, double, string, string, string, int>((_, _, s, u, _, _) => { since = s; until = u; })
            .ReturnsAsync(new[]
            {
                // Newest first, as the database returns them.
                Row("h2", CallTime.AddMinutes(-4), "Fire alarm to Engine 1, 16 Shepherd Ave", callType: "alarm", summary: "Alarm at 16 Shepherd Ave"),
                Row("h1", CallTime.AddMinutes(-9), "Engine 1 back in quarters", src: 1201),
            });
        _db.Setup(d => d.GetInsightAsync("h2")).ReturnsAsync(new TransmissionInsight { TransmissionId = "h2", IncidentId = "h2" });
        var service = CreateService(out _);
        _handler.Responses["/swagger/v1/swagger.json"] = (HttpStatusCode.OK, SwaggerWithV2);
        _handler.Responses["/v2/transmission"] = (HttpStatusCode.OK, OnSceneResponse);

        await service.AnalyzeAsync(V2Log(), CancellationToken.None);

        Assert.DoesNotContain("/transmission", _handler.Paths);
        Assert.Equal((CallTime - UnitRadios.UnitWindow).ToString("o"), since);
        Assert.Equal(CallTime.ToString("o"), until);

        var body = V2Body();
        Assert.Equal("fire", body.GetProperty("service").GetString());
        var tx = body.GetProperty("transmission");
        Assert.Equal("Engine 1 on scene, nothing showing", tx.GetProperty("text").GetString());
        Assert.Equal(CallTime, tx.GetProperty("timestamp").GetDateTime().ToUniversalTime());
        Assert.Equal(1201, tx.GetProperty("sourceId").GetInt32());
        Assert.Equal("Engine 1", tx.GetProperty("sourceAlias").GetString());
        Assert.Equal(3, tx.GetProperty("talkgroupId").GetInt32());
        Assert.Equal("Fire Ops", tx.GetProperty("talkgroupAlias").GetString());
        Assert.Equal("1201 → 1", tx.GetProperty("speakerChain").GetString());
        // Each radio of the chain, named from the aliases: "Dispatch" is a console, "Engine 1" a unit.
        var speakers = tx.GetProperty("speakers").EnumerateArray().ToList();
        Assert.Equal(new[] { 1201, 1 }, speakers.Select(sp => sp.GetProperty("id").GetInt32()));
        Assert.Equal("Engine 1", speakers[0].GetProperty("alias").GetString());
        Assert.False(speakers[0].GetProperty("console").GetBoolean());
        Assert.True(speakers[1].GetProperty("console").GetBoolean());

        var history = body.GetProperty("history").EnumerateArray().ToList();
        Assert.Equal(new[] { "h1", "h2" }, history.Select(h => h.GetProperty("id").GetString()));
        Assert.Equal("Engine 1", history[0].GetProperty("sourceAlias").GetString());
        Assert.Equal("Dispatch", history[1].GetProperty("sourceAlias").GetString());
        Assert.Equal("alarm", history[1].GetProperty("callType").GetString());
        Assert.Equal("Alarm at 16 Shepherd Ave", history[1].GetProperty("summary").GetString());
        Assert.Equal(JsonValueKind.Null, history[0].GetProperty("callType").ValueKind);
    }

    [Fact]
    public async Task Analyze_V2LeavesOutHistoryWithNoTranscript()
    {
        _db.Setup(d => d.GetChannelHistoryAsync(It.IsAny<string>(), It.IsAny<double>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()))
            .ReturnsAsync(new[] { Row("h2", CallTime.AddMinutes(-1), "  "), Row("h1", CallTime.AddMinutes(-2), "Engine 1 responding") });
        var service = CreateService(out _);
        _handler.Responses["/swagger/v1/swagger.json"] = (HttpStatusCode.OK, SwaggerWithV2);
        _handler.Responses["/v2/transmission"] = (HttpStatusCode.OK, "{}");

        await service.AnalyzeAsync(V2Log(), CancellationToken.None);

        Assert.Equal(new[] { "h1" }, V2Body().GetProperty("history").EnumerateArray().Select(h => h.GetProperty("id").GetString()));
    }

    // ---- Limits ----

    [Fact]
    public void BuildV2Request_KeepsTheTenMostRecentHistoryCalls()
    {
        var history = Enumerable.Range(0, 14)
            .Select(i => Call($"call number {i}", CallTime.AddMinutes(-14 + i), $"h{i}"))
            .ToList();

        var body = RemoteTranscriptionClient.BuildTransmissionV2Request(Call("now"), history, "fire", null, null)!;

        var ids = body["history"]!.AsArray().Select(h => h!["id"]!.GetValue<string>()).ToList();
        Assert.Equal(Enumerable.Range(4, 10).Select(i => $"h{i}"), ids);
    }

    [Fact]
    public void BuildV2Request_DropsTheOldestHistoryToStayUnder6000Characters()
    {
        var history = Enumerable.Range(0, 5)
            .Select(i => Call(new string((char)('a' + i), 1800), CallTime.AddMinutes(-5 + i), $"h{i}"))
            .ToList();

        var body = RemoteTranscriptionClient.BuildTransmissionV2Request(Call("now"), history, null, null, null)!;

        var items = body["history"]!.AsArray();
        Assert.Equal(new[] { "h2", "h3", "h4" }, items.Select(h => h!["id"]!.GetValue<string>()));
        Assert.True(items.Sum(h => h!["text"]!.GetValue<string>().Length) <= RemoteTranscriptionClient.MaxHistoryTextLength);
    }

    [Fact]
    public void BuildV2Request_TrimsTextsAndShortFieldsAndStripsControlCharacters()
    {
        var current = new TransmissionV2Call
        {
            Text = "  " + new string('x', 2500) + "  ",
            Timestamp = CallTime.ToString("o"),
            SourceAlias = "Engine\n1\u0007",
            TalkgroupAlias = new string('t', 150),
            SpeakerChain = string.Join(" → ", Enumerable.Range(100000, 20)),
        };
        var history = new[]
        {
            new TransmissionV2Call { Id = "h1", Text = "Fire alarm", Timestamp = CallTime.AddMinutes(-1).ToString("o"),
                CallType = new string('c', 120), Summary = new string('s', 700) },
        };

        var body = RemoteTranscriptionClient.BuildTransmissionV2Request(current, history, null, null, null)!;

        var tx = body["transmission"]!;
        Assert.Equal(2000, tx["text"]!.GetValue<string>().Length);
        Assert.Equal("Engine 1", tx["sourceAlias"]!.GetValue<string>());
        Assert.Equal(100, tx["talkgroupAlias"]!.GetValue<string>().Length);
        var chain = tx["speakerChain"]!.GetValue<string>();
        Assert.True(chain.Length <= 100);
        // Cut between IDs, never through one.
        Assert.All(chain.Split(" → "), id => Assert.Equal(6, id.Length));
        var h = body["history"]![0]!;
        Assert.Equal(100, h["callType"]!.GetValue<string>().Length);
        Assert.Equal(500, h["summary"]!.GetValue<string>().Length);
    }

    [Fact]
    public void BuildV2Request_DropsHistoryLaterThanTheCallAndBlankCalls()
    {
        var history = new[]
        {
            Call("earlier", CallTime.AddMinutes(-1), "early"),
            Call("   ", CallTime.AddMinutes(-1), "blank"),
            Call("later", CallTime.AddSeconds(1), "late"),
        };

        var body = RemoteTranscriptionClient.BuildTransmissionV2Request(Call("now"), history, null, null, null)!;

        Assert.Equal(new[] { "early" }, body["history"]!.AsArray().Select(h => h!["id"]!.GetValue<string>()));
        Assert.Null(RemoteTranscriptionClient.BuildTransmissionV2Request(Call("  "), history, null, null, null));
    }

    [Fact]
    public void BuildV2Request_LocalityWithACommaIsLeftToTheServerDefault()
    {
        var body = RemoteTranscriptionClient.BuildTransmissionV2Request(Call("now"), Array.Empty<TransmissionV2Call>(), "police", "Salem, NH", " NH ")!;

        Assert.Null(body["defaultCity"]);
        Assert.Equal("NH", body["defaultState"]!.GetValue<string>());
        Assert.Equal("police", body["service"]!.GetValue<string>());
    }

    // ---- Response ----

    [Fact]
    public void ParseTransmission_ReadsRelatedCallAndLocationSource()
    {
        var insight = RemoteTranscriptionClient.ParseTransmission(JsonDocument.Parse(OnSceneResponse).RootElement);
        Assert.True(insight.IsIncident);
        Assert.Equal("h2", insight.RelatedCallId);
        Assert.Null(insight.LocationSource);

        var withSource = RemoteTranscriptionClient.ParseTransmission(JsonDocument.Parse(
            """{"callType":"fire","relatedCallId":null,"locationSource":"history"}""").RootElement);
        Assert.Null(withSource.RelatedCallId);
        Assert.Equal("history", withSource.LocationSource);

        var unknown = RemoteTranscriptionClient.ParseTransmission(JsonDocument.Parse(
            """{"callType":"fire","locationSource":"somewhere"}""").RootElement);
        Assert.Null(unknown.LocationSource);

        // A v1 response has neither field.
        var v1 = RemoteTranscriptionClient.ParseTransmission(JsonDocument.Parse(FireResponse).RootElement);
        Assert.Null(v1.RelatedCallId);
        Assert.Null(v1.LocationSource);
    }

    [Fact]
    public async Task ExtractV2_IgnoresARelatedCallIdThatWasNotSent()
    {
        CreateService(out var remote);
        _handler.Responses["/v2/transmission"] = (HttpStatusCode.OK, OnSceneResponse); // links "h2"

        var insight = await remote.ExtractTransmissionV2Async(Call("Engine 1 on scene"),
            new[] { Call("Fire alarm", CallTime.AddMinutes(-1), "h1") }, "fire");

        Assert.NotNull(insight);
        Assert.Null(insight!.RelatedCallId);
    }

    [Fact]
    public async Task ExtractV2_ServerErrorReturnsNull()
    {
        CreateService(out var remote);
        _handler.Responses["/v2/transmission"] = (HttpStatusCode.BadRequest, """{"error":"bad"}""");

        Assert.Null(await remote.ExtractTransmissionV2Async(Call("Engine 1 on scene"), Array.Empty<TransmissionV2Call>(), "fire"));
    }

    // ---- History analysis range ----

    [Theory]
    [InlineData(2)]
    [InlineData(null)]
    public async Task Backfill_OnlyLooksBackTheChosenNumberOfDays(int? days)
    {
        var sinces = new List<string?>();
        _db.Setup(d => d.CountUnanalyzedAsync(It.IsAny<string?>()))
            .Callback<string?>(s => sinces.Add(s)).ReturnsAsync(0);
        _db.Setup(d => d.GetUnanalyzedAsync(It.IsAny<int>(), It.IsAny<string?>()))
            .Callback<int, string?>((_, s) => sinces.Add(s)).ReturnsAsync(Array.Empty<CallLog>());
        var service = CreateService(out _);
        _handler.Responses["/swagger/v1/swagger.json"] = (HttpStatusCode.OK, SwaggerWithTransmission);

        var started = DateTime.UtcNow;
        Assert.True(service.StartBackfill(days));
        for (var i = 0; i < 100 && service.GetBackfillStatus().Running; i++) await Task.Delay(20);
        Assert.False(service.GetBackfillStatus().Running);

        Assert.Equal(2, sinces.Count);
        if (days is null)
        {
            Assert.All(sinces, Assert.Null);
        }
        else
        {
            Assert.All(sinces, s =>
            {
                var since = DateTime.Parse(s!, null, System.Globalization.DateTimeStyles.RoundtripKind);
                Assert.InRange(since, started.AddDays(-days.Value).AddSeconds(-5), DateTime.UtcNow.AddDays(-days.Value));
            });
        }
    }

    // ---- Grouping by related call ----

    private IncidentAnalysisService V2ServiceWithHistory()
    {
        _db.Setup(d => d.GetChannelHistoryAsync(It.IsAny<string>(), It.IsAny<double>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()))
            .ReturnsAsync(new[] { Row("h2", CallTime.AddMinutes(-4), "Fire alarm to Engine 1, 16 Shepherd Ave", callType: "alarm") });
        var service = CreateService(out _);
        _handler.Responses["/swagger/v1/swagger.json"] = (HttpStatusCode.OK, SwaggerWithV2);
        _handler.Responses["/v2/transmission"] = (HttpStatusCode.OK, OnSceneResponse);
        return service;
    }

    [Fact]
    public async Task Analyze_LinkedFollowUpWithoutCoordinatesJoinsTheRelatedIncident()
    {
        _db.Setup(d => d.GetInsightAsync("h2")).ReturnsAsync(new TransmissionInsight { TransmissionId = "h2", IncidentId = "first" });
        var service = V2ServiceWithHistory();

        var insight = await service.AnalyzeAsync(V2Log(), CancellationToken.None);

        Assert.Null(insight!.Lat);
        Assert.Equal("h2", insight.RelatedCallId);
        Assert.Equal("first", insight.IncidentId);
        Assert.Equal("first", _saved.Single().IncidentId);
        Assert.Equal("h2", _saved.Single().RelatedCallId);
    }

    [Fact]
    public async Task Analyze_FollowUpOfACallWithoutALocationStartsTheirIncident()
    {
        _db.Setup(d => d.GetInsightAsync("h2")).ReturnsAsync(new TransmissionInsight { TransmissionId = "h2", IsIncident = true });
        var service = V2ServiceWithHistory();

        var insight = await service.AnalyzeAsync(V2Log(), CancellationToken.None);

        Assert.Equal("h2", insight!.IncidentId);
        _db.Verify(d => d.SetIncidentIdAsync("h2", "h2"), Times.Once);
    }

    [Fact]
    public async Task Analyze_LinkToRoutineChatterStartsNoIncident()
    {
        _db.Setup(d => d.GetInsightAsync("h2")).ReturnsAsync(new TransmissionInsight { TransmissionId = "h2" });
        var service = V2ServiceWithHistory();

        var insight = await service.AnalyzeAsync(V2Log(), CancellationToken.None);

        Assert.Null(insight!.IncidentId);
        _db.Verify(d => d.SetIncidentIdAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        _db.Verify(d => d.FindIncidentCandidatesAsync(It.IsAny<double?>(), It.IsAny<double?>(), It.IsAny<double>(),
            It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    // ---- Field-unit radios ----

    private static ChannelHistoryCall ChainRow(string id, DateTime when, string text, string chain, string? callType = null) => new()
    {
        Id = id, Timestamp = when.ToString("o"), Transcription = text, SourceID = 1, TargetID = 3, SpeakerChain = chain, CallType = callType,
    };

    [Fact]
    public void UnitRadios_HeardReadsTheChainThenTheSource()
    {
        Assert.Equal(new[] { 864256, 2 }, UnitRadios.Heard("864256 → 2 → 864256 → 2", 2).Distinct());
        Assert.Equal(new[] { 5 }, UnitRadios.Heard(null, 5));
        Assert.Equal(new[] { 7, 1 }, UnitRadios.Heard("7 -> x", 1));
        Assert.Empty(UnitRadios.Heard("  ", null));
    }

    [Fact]
    public void UnitRadios_ClassifyFindsTheRadioThatAnswersEveryone()
    {
        var traffic = new[] { ("101 → 1", (int?)1), ("102 → 1", 1), ("103 → 1", 1), ("104 → 1", 1), ("101 → 1", 1) };
        var radios = UnitRadios.Classify(traffic.Select(t => ((string?)t.Item1, t.Item2)));
        Assert.True(radios.Decided);
        Assert.Equal(new[] { 1 }, radios.Consoles);
        Assert.True(radios.IsConsole(1, null));
        Assert.False(radios.IsConsole(101, null));
        Assert.True(radios.IsConsole(101, "Fire Alarm"));   // an alias decides first
        Assert.False(radios.IsConsole(1, "Engine 1"));
        // Too little traffic to tell: unknown, unless an alias says.
        var quiet = UnitRadios.Classify(new[] { ((string?)"101 → 1", (int?)1) });
        Assert.False(quiet.Decided);
        Assert.Null(quiet.IsConsole(1, null));
    }

    [Fact]
    public void UnitRadios_SelectHistoryPutsTheUnitsOwnCallsBeforeRecentTraffic()
    {
        var radios = new UnitRadios.ChannelRadios(new HashSet<int> { 1 }, true);
        // The unit's dispatch 40 minutes ago, then a busy channel of other units.
        var rows = new List<ChannelHistoryCall> { ChainRow("dispatch", CallTime.AddMinutes(-40), "Car 12, stop at 5 Elm St", "864012 → 1", "traffic_stop") };
        for (var i = 0; i < 15; i++)
            rows.Add(ChainRow($"other{i}", CallTime.AddMinutes(-14 + i * 0.5), $"Car {i} copy", $"8641{i:00} → 1"));
        var picked = UnitRadios.SelectHistory(new HashSet<int> { 864012 }, rows, radios, _ => null, CallTime,
            IncidentGrouping.Window, 10);

        Assert.Equal(10, picked.Count);
        Assert.Equal("dispatch", picked[0].Row.Id);           // oldest first, and kept
        Assert.True(picked[0].SharesUnit);
        Assert.All(picked.Skip(1), p => Assert.False(p.SharesUnit));
        Assert.Equal("other14", picked[^1].Row.Id);           // then the newest traffic
        // Without a unit, history is the recent window as before.
        var plain = UnitRadios.SelectHistory(new HashSet<int>(), rows, radios, _ => null, CallTime, IncidentGrouping.Window, 10);
        Assert.DoesNotContain(plain, p => p.Row.Id == "dispatch");
    }

    [Fact]
    public void BuildV2Request_TrimsOtherTrafficBeforeTheUnitsOwnCalls()
    {
        var history = new List<TransmissionV2Call> { Call("unit dispatch", CallTime.AddMinutes(-40), "u") with { SharesUnit = true } };
        history.AddRange(Enumerable.Range(0, 12).Select(i => Call($"chatter {i}", CallTime.AddMinutes(-12 + i), $"c{i}")));

        var body = RemoteTranscriptionClient.BuildTransmissionV2Request(Call("now"), history, null, null, null)!;

        var ids = body["history"]!.AsArray().Select(h => h!["id"]!.GetValue<string>()).ToList();
        Assert.Equal(RemoteTranscriptionClient.MaxHistoryItems, ids.Count);
        Assert.Equal("u", ids[0]);
        Assert.Equal("c11", ids[^1]);
        Assert.DoesNotContain("c0", ids);
    }

    [Fact]
    public async Task Analyze_V2SendsAUnitsEarlierDispatchAndMarksConsolesFromChannelTraffic()
    {
        var rows = new List<ChannelHistoryCall> { ChainRow("dispatch", CallTime.AddMinutes(-40), "Car 12, stop at 5 Elm St", "864012 → 1", "traffic_stop") };
        for (var i = 0; i < 12; i++)
            rows.Add(ChainRow($"other{i}", CallTime.AddMinutes(-12 + i * 0.5), $"Car {i} copy", $"8641{i:00} → 1"));
        _db.Setup(d => d.GetChannelHistoryAsync(It.IsAny<string>(), It.IsAny<double>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()))
            .ReturnsAsync(rows);
        var service = CreateService(out _);
        _handler.Responses["/swagger/v1/swagger.json"] = (HttpStatusCode.OK, SwaggerWithV2);
        _handler.Responses["/v2/transmission"] = (HttpStatusCode.OK, "{}");
        var log = new CallLog("tx1", CallTime.ToString("o"), 154.43, "Salem PD", "Police", null, null, "tx1.raw", 4,
            "Warrant confirmed", sourceID: 1, targetID: 3, speakerChain: "864012 → 1");

        await service.AnalyzeAsync(log, CancellationToken.None);

        var body = V2Body();
        var speakers = body.GetProperty("transmission").GetProperty("speakers").EnumerateArray().ToList();
        Assert.False(speakers[0].GetProperty("console").GetBoolean());   // 864012: a unit
        Assert.True(speakers[1].GetProperty("console").GetBoolean());    // 1: answers everyone
        var history = body.GetProperty("history").EnumerateArray().Select(h => h.GetProperty("id").GetString()).ToList();
        Assert.Equal("dispatch", history[0]);
        Assert.Equal(RemoteTranscriptionClient.MaxHistoryItems, history.Count);
    }

    [Theory]
    // The setting, never more than the server accepts; an older server without limits takes 10.
    [InlineData(null, "{\"maxHistoryCalls\": 12, \"maxHistoryCharacters\": 9000}", 10)]
    [InlineData("5", "{\"maxHistoryCalls\": 12, \"maxHistoryCharacters\": 9000}", 5)]
    [InlineData("20", "{\"maxHistoryCalls\": 12, \"maxHistoryCharacters\": 9000}", 12)]
    [InlineData("20", "{\"status\": \"ok\"}", 10)]
    public async Task Analyze_V2SendsTheConfiguredHistoryWithinTheServersLimit(string? setting, string health, int expected)
    {
        var rows = Enumerable.Range(0, 30).Select(i => ChainRow($"other{i}", CallTime.AddMinutes(-14 + i * 0.4), $"Car {i} copy", $"8641{i:00} → 1")).ToList();
        _db.Setup(d => d.GetChannelHistoryAsync(It.IsAny<string>(), It.IsAny<double>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()))
            .ReturnsAsync(rows);
        if (setting is not null) _settings[RemoteTranscriptionClient.HistoryCallsSetting] = setting;
        var service = CreateService(out _);
        _handler.Responses["/swagger/v1/swagger.json"] = (HttpStatusCode.OK, SwaggerWithV2);
        _handler.Responses["/health"] = (HttpStatusCode.OK, health);
        _handler.Responses["/v2/transmission"] = (HttpStatusCode.OK, "{}");
        var log = new CallLog("tx1", CallTime.ToString("o"), 154.43, "Salem PD", "Police", null, null, "tx1.raw", 4,
            "Warrant confirmed", sourceID: 1, targetID: 3, speakerChain: "864099 → 1");

        await service.AnalyzeAsync(log, CancellationToken.None);

        Assert.Equal(expected, V2Body().GetProperty("history").GetArrayLength());
    }

    [Fact]
    public void BuildV2Request_KeepsHistoryTextWithinTheServersLimit()
    {
        var history = Enumerable.Range(0, 20).Select(i => Call(new string('x', 900), CallTime.AddMinutes(-20 + i), $"c{i}")).ToList();
        var body = RemoteTranscriptionClient.BuildTransmissionV2Request(Call("now"), history, null, null, null,
            new RemoteTranscriptionClient.HistoryLimits(20, 9000))!;
        Assert.Equal(10, body["history"]!.AsArray().Count);   // 10 x 900 characters
        Assert.Equal("c19", body["history"]!.AsArray()[^1]!["id"]!.GetValue<string>());
    }
}
