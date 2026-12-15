using Dapper;
using OpenScanner.Server.Interfaces;

namespace OpenScanner.Server.Services;

/// <summary>Decoded P25 metadata, kept separate from recordings and emergency notifications.</summary>
public sealed record P25Report(string Received, double Frequency, string AlphaTag, string Nac,
    string Kind, string Detail, int? UnitId, string? Direction, double? Lat, double? Lon);

/// <summary>Serialize writes off the decoder thread and bound both backlog and history.</summary>
public sealed class P25DataStore(IDatabase db, ILogger<P25DataStore> logger) : BackgroundService
{
    private readonly System.Threading.Channels.Channel<P25Report> _queue =
        System.Threading.Channels.Channel.CreateBounded<P25Report>(512);

    internal void Enqueue(P25Report report)
    {
        if (!_queue.Writer.TryWrite(report)) logger.LogWarning("P25 data queue full, dropped report");
    }

    internal void Save(P25Report report)
    {
        using var conn = db.GetConnection();
        using var tx = conn.BeginTransaction();
        conn.Execute("""
            INSERT INTO p25_data (received, frequency, alphaTag, nac, kind, detail, unitId, direction, lat, lon)
            VALUES (@Received, @Frequency, @AlphaTag, @Nac, @Kind, @Detail, @UnitId, @Direction, @Lat, @Lon);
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
            catch (Exception ex) { logger.LogWarning(ex, "Could not store P25 data"); }
        }
    }
}
