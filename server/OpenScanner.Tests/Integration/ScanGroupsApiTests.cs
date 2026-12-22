using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace OpenScanner.Tests;

public class ScanGroupsApiTests(TwoMockSdrsFactory factory) : IClassFixture<TwoMockSdrsFactory>
{
    private readonly HttpClient _client = factory.CreateClient();

    private async Task<List<JsonElement>> Get(string url) => (await _client.GetFromJsonAsync<List<JsonElement>>(url))!;

    private async Task<int> Create(string name, bool avoid = false)
    {
        var res = await _client.PostAsJsonAsync("/api/scan-groups", new { name, avoid });
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
    }

    [Fact]
    public async Task CreatesRenamesAndDeletes()
    {
        var id = await Create("  Fire  ");
        var created = (await Get("/api/scan-groups")).Single(g => g.GetProperty("id").GetInt32() == id);
        Assert.Equal("Fire", created.GetProperty("name").GetString());
        Assert.False(created.GetProperty("avoid").GetBoolean());

        (await _client.PutAsJsonAsync($"/api/scan-groups/{id}", new { name = "EMS", avoid = true })).EnsureSuccessStatusCode();
        var updated = (await Get("/api/scan-groups")).Single(g => g.GetProperty("id").GetInt32() == id);
        Assert.Equal("EMS", updated.GetProperty("name").GetString());
        Assert.True(updated.GetProperty("avoid").GetBoolean());

        (await _client.DeleteAsync($"/api/scan-groups/{id}")).EnsureSuccessStatusCode();
        Assert.DoesNotContain(await Get("/api/scan-groups"), g => g.GetProperty("id").GetInt32() == id);
    }

    [Fact]
    public async Task RejectsABlankNameAndAnUnknownGroup()
    {
        var id = await Create("Named");
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PostAsJsonAsync("/api/scan-groups", new { name = " ", avoid = false })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PutAsJsonAsync($"/api/scan-groups/{id}", new { name = "", avoid = false })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.PutAsJsonAsync("/api/scan-groups/99999", new { name = "x", avoid = false })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.DeleteAsync("/api/scan-groups/99999")).StatusCode);
    }

    /// <summary>Avoiding a group lets go of a held channel in it, and deleting the group keeps the channel.</summary>
    [Fact]
    public async Task AvoidingAGroupReleasesItsHeldChannel_AndDeletingItKeepsTheChannel()
    {
        const double frequency = 153.4175;
        var id = await Create("Held");
        (await _client.PostAsJsonAsync("/api/channels", new { frequency, alphaTag = "Held PD", mode = "NFM", groupId = id })).EnsureSuccessStatusCode();
        (await _client.PutAsJsonAsync("/api/scanner/hold", new { frequency })).EnsureSuccessStatusCode();
        Assert.Equal(frequency, await Held());

        (await _client.PutAsJsonAsync($"/api/scan-groups/{id}", new { name = "Held", avoid = false })).EnsureSuccessStatusCode();
        Assert.Equal(frequency, await Held());
        (await _client.PutAsJsonAsync($"/api/scan-groups/{id}", new { name = "Held", avoid = true })).EnsureSuccessStatusCode();
        Assert.Null(await Held());

        (await _client.DeleteAsync($"/api/scan-groups/{id}")).EnsureSuccessStatusCode();
        var channel = (await Get("/api/channels")).Single(c => c.GetProperty("alphaTag").GetString() == "Held PD");
        Assert.True(!channel.TryGetProperty("groupId", out var group) || group.ValueKind == JsonValueKind.Null);
    }

    private async Task<double?> Held()
    {
        var state = await _client.GetFromJsonAsync<JsonElement>("/api/scanner");
        return state.TryGetProperty("manualHoldFrequency", out var held) && held.ValueKind == JsonValueKind.Number ? held.GetDouble() : null;
    }
}
