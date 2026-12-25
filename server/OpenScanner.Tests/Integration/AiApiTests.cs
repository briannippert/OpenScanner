using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;
using OpenScanner.Server.Services;
using Xunit;

namespace OpenScanner.Tests;

public class AiApiTests(TempDbWebAppFactory factory) : IClassFixture<TempDbWebAppFactory>
{
    private readonly HttpClient _client = factory.CreateClient();

    private async Task<string[]> Ids(string url) =>
        (await _client.GetFromJsonAsync<List<JsonElement>>(url))!.Select(c => c.GetProperty("id").GetString()!).ToArray();

    private async Task Save(string id, DateTime when, string callType, string service, double? lat)
    {
        var db = factory.Services.GetRequiredService<IDatabase>();
        await db.SaveTransmissionAsync(new CallLog(id, when.ToString("o"), 154.0, "FD", "", null, null, $"{id}.wav", 3, "Engine 2 respond"));
        await db.SaveInsightAsync(new TransmissionInsight
        {
            TransmissionId = id, AnalyzedAt = when.ToString("o"), IsIncident = true, CallType = callType, Service = service,
            Summary = "s", Address = "45 Main Street", Lat = lat, Lon = lat is null ? null : -71.23,
        });
    }

    [Fact]
    public async Task FiltersCallsByTimeTypeServiceAndLocation()
    {
        // A window of its own, so other calls in this database don't show up.
        var day = new DateTime(2026, 3, 9, 12, 0, 0, DateTimeKind.Utc);
        await Save("fire", day, "fire", "fire", 42.7);
        await Save("theft", day.AddHours(1), "theft", "police", 42.8);
        await Save("nowhere", day.AddHours(2), "alarm", "fire", null);
        await Save("nextday", day.AddDays(1), "fire", "fire", 42.7);
        const string window = "since=2026-03-09T00:00:00Z&until=2026-03-10T00:00:00Z";

        Assert.Equal(["theft", "fire"], await Ids($"/api/ai/calls?{window}"));
        Assert.Equal(["nowhere", "theft", "fire"], await Ids($"/api/ai/incidents?{window}"));
        Assert.Equal(["fire"], await Ids($"/api/ai/calls?{window}&service=%20FIRE%20"));
        Assert.Equal(["theft"], await Ids($"/api/ai/calls?{window}&callTypes=theft,%20assault"));
        Assert.Equal(["nowhere"], await Ids($"/api/ai/incidents?{window}&limit=0")); // at least one
        Assert.DoesNotContain("fire", await Ids("/api/ai/incidents?since=" + DateTime.UtcNow.AddMinutes(-1).ToString("o")));
    }

    [Fact]
    public async Task ACallWithoutALocationStartsTheIncidentOfALaterOneAtItsAddress()
    {
        var db = factory.Services.GetRequiredService<IDatabase>();
        var when = new DateTime(2026, 4, 9, 12, 0, 0, DateTimeKind.Utc);
        await Save("ems", when, "medical", "fire", null);

        var id = await IncidentGrouping.ResolveAsync(db, new GroupingCall("fd", when.AddMinutes(2).ToString("o"), "Other FD",
            "Squad 1 respond", "fire", "medical", "45 Main St", null, null, null));

        Assert.Equal("ems", id);
        Assert.Equal("ems", (await db.GetInsightAsync("ems"))!.IncidentId);
    }

    [Theory]
    [InlineData("/api/ai/calls?since=yesterday")]
    [InlineData("/api/ai/incidents?until=soon")]
    public async Task RejectsDatesItCannotRead(string url) =>
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.GetAsync(url)).StatusCode);

    [Fact]
    public async Task ReportsWhetherAnalysisIsSwitchedOn()
    {
        var db = factory.Services.GetRequiredService<IDatabase>();
        await db.SetSettingAsync("AiFeaturesEnabled", "true");
        // An address that is not a web address is never contacted.
        var caps = await _client.GetFromJsonAsync<JsonElement>("/api/ai/capabilities?url=not-a-url");
        Assert.False(caps.GetProperty("supported").GetBoolean());
        Assert.True(caps.GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public async Task StoppingAnIdleAnalysisIsHarmless()
    {
        var res = await _client.PostAsync("/api/ai/backfill/stop", null);
        res.EnsureSuccessStatusCode();
        Assert.False((await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("running").GetBoolean());
    }
}
