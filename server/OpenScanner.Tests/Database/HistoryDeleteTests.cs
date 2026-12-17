using Dapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using OpenScanner.Server;
using OpenScanner.Server.Models;
using Xunit;

namespace OpenScanner.Tests;

/// <summary>Deleting calls removes their rows together and leaves nothing pointing at them.</summary>
public class HistoryDeleteTests : IDisposable
{
    // Its own folder: clearing history deletes every file in the database folder's recordings.
    private readonly string _dir = Directory.CreateTempSubdirectory("openscanner-history-").FullName;
    private readonly Database _db;

    public HistoryDeleteTests()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = $"Data Source={Path.Combine(_dir, "test.db")}",
        }).Build();
        _db = new Database(config, NullLogger<Database>.Instance);
        Directory.CreateDirectory(Path.Combine(_dir, "recordings"));
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private async Task SaveCall(string id)
    {
        await File.WriteAllTextAsync(Path.Combine(_dir, "recordings", $"{id}.mp3"), "audio");
        await _db.SaveTransmissionAsync(new CallLog(id, DateTime.UtcNow.ToString("o"), 155.0, "Tag", "Desc", null, null, $"{id}.mp3", 5.0));
        using var conn = _db.GetConnection();
        conn.Execute("INSERT INTO radio_events (id, timestamp, type, label, frequency, transmissionId) VALUES (@Event, @Now, 'TONE_OUT', 'Tone', 155.0, @Id)",
            new { Event = $"event-{id}", Now = DateTime.UtcNow.ToString("o"), Id = id });
    }

    private string? EventLink(string id)
    {
        using var conn = _db.GetConnection();
        return conn.ExecuteScalar<string?>("SELECT transmissionId FROM radio_events WHERE id = @Id", new { Id = $"event-{id}" });
    }

    [Fact]
    public async Task DeletingACall_RemovesItsAudioAndUnlinksItsEvents()
    {
        await SaveCall("a");
        await SaveCall("b");

        await _db.DeleteTransmissionAsync("a");

        Assert.False(File.Exists(Path.Combine(_dir, "recordings", "a.mp3")));
        Assert.Null(EventLink("a"));
        Assert.Equal("b", EventLink("b"));
        Assert.Equal(new[] { "b" }, (await _db.GetHistoryAsync(10)).Select(c => c.Id));
    }

    [Fact]
    public async Task ClearingHistory_AlsoClearsIncidentSummariesAndEventLinks()
    {
        await SaveCall("a");
        using (var conn = _db.GetConnection())
            conn.Execute("INSERT INTO incident_summaries (incidentId, updatedAt) VALUES ('inc-1', @Now)", new { Now = DateTime.UtcNow.ToString("o") });

        await _db.ClearHistoryAsync();

        using var check = _db.GetConnection();
        Assert.Equal(0, check.ExecuteScalar<int>("SELECT COUNT(*) FROM incident_summaries"));
        Assert.Equal(1, check.ExecuteScalar<int>("SELECT COUNT(*) FROM radio_events")); // events keep their own history
        Assert.Null(EventLink("a"));
        Assert.Empty(await _db.GetHistoryAsync(10));
    }
}
