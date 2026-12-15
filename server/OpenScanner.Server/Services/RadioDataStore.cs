using Dapper;
using OpenScanner.Server.Interfaces;

namespace OpenScanner.Server.Services;

/// <summary>Decoded radio metadata, kept separate from recordings and emergency notifications.</summary>
public sealed record RadioReport(string Received, double Frequency, string AlphaTag, string Nac,
    string Kind, string Detail, int? UnitId, string? Direction, double? Lat, double? Lon,
    string Protocol = "P25", int? ColorCode = null, int? Slot = null);

/// <summary>Serialize writes off the decoder thread and bound both backlog and history.</summary>
public sealed class RadioDataStore(IDatabase db, ILogger<RadioDataStore> logger) : BackgroundService
{
    private readonly System.Threading.Channels.Channel<RadioReport> _queue =
        System.Threading.Channels.Channel.CreateBounded<RadioReport>(512);

    internal void Enqueue(RadioReport report)
    {
        if (!_queue.Writer.TryWrite(report)) logger.LogWarning("radio data queue full, dropped report");
    }

    internal void Save(RadioReport report)
    {
        using var conn = db.GetConnection();
        using var tx = conn.BeginTransaction();
        conn.Execute("""
            INSERT INTO p25_data (received, frequency, alphaTag, nac, kind, detail, unitId, direction, lat, lon, protocol, colorCode, slot)
            VALUES (@Received, @Frequency, @AlphaTag, @Nac, @Kind, @Detail, @UnitId, @Direction, @Lat, @Lon, @Protocol, @ColorCode, @Slot);
            DELETE FROM p25_data WHERE id <= last_insert_rowid() - 5000;
            """, report, tx);
        tx.Commit();
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var report in _queue.Reader.ReadAllAsync(stoppingToken))
        {
            try { Save(report); }
            catch (Exception ex) { logger.LogWarning(ex, "Could not store radio data"); }
        }
    }
}
