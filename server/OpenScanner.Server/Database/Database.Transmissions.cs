using System.Globalization;
using Dapper;
using Microsoft.Data.Sqlite;
using OpenScanner.Server.Models;
using Microsoft.Extensions.Configuration;
using OpenScanner.Server.Interfaces;

namespace OpenScanner.Server;

// Recorded calls: saving, history, search and statistics.
public partial class Database
{
    /// <inheritdoc />
    public async Task SaveTransmissionAsync(CallLog log)
    {
        using var conn = GetConnection();
        if (string.IsNullOrEmpty(log.Timestamp))
        {
            // Same round-trip format as RecordingService so string ordering stays chronological.
            log.Timestamp = DateTime.UtcNow.ToString("o");
        }

        await conn.ExecuteAsync(SqlLoader.GetSql("Transmissions/Insert.sql"), log);
    }

    /// <inheritdoc />
    public async Task UpdateTranscriptionAsync(string id, string? transcription)
    {
        using var conn = GetConnection();
        await conn.ExecuteAsync("UPDATE transmissions SET transcription = @Transcription WHERE id = @Id", new { Id = id, Transcription = transcription });
    }

    /// <inheritdoc />
    public async Task<IEnumerable<CallLog>> GetHistoryAsync(int limit = 100)
    {
        using var conn = GetConnection();
        return await WithInsightsAsync(conn, await conn.QueryAsync<CallLog>(SqlLoader.GetSql("Transmissions/GetHistory.sql"), new { Limit = limit }));
    }
    
    /// <inheritdoc />
    public async Task<DbStats> GetDbStatsAsync()
    {
        using var conn = GetConnection();
        var total = await conn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM transmissions");
        var transcribed = await conn.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM transmissions WHERE transcription IS NOT NULL AND transcription != ''");
        var oldest = await conn.ExecuteScalarAsync<string?>("SELECT MIN(timestamp) FROM transmissions");
        var newest = await conn.ExecuteScalarAsync<string?>("SELECT MAX(timestamp) FROM transmissions");
        return new DbStats(total, transcribed, Math.Max(0, total - transcribed), oldest, newest);
    }

    /// <inheritdoc />
    public async Task<DbSummary> GetDbSummaryAsync()
    {
        using var conn = GetConnection();
        var check = await conn.ExecuteScalarAsync<string?>("PRAGMA quick_check(1)");
        var tables = await conn.QueryAsync<string>("SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' ORDER BY name");
        var rows = new Dictionary<string, long>();
        foreach (var table in tables) rows[table] = await conn.ExecuteScalarAsync<long>($"SELECT COUNT(*) FROM \"{table}\"");
        var modes = await conn.QueryAsync<(string Mode, long Count)>("SELECT COALESCE(mode, ''), COUNT(*) FROM channels GROUP BY COALESCE(mode, '')");
        return new DbSummary(check, rows, modes.ToDictionary(m => m.Mode, m => m.Count));
    }

    /// <inheritdoc />
    public async Task<IEnumerable<CallLog>> GetUntranscribedSinceAsync(DateTime sinceUtc)
    {
        using var conn = GetConnection();
        // Timestamps are stored as round-trip ("o") UTC strings, so a lexicographic
        // compare against the same format is chronological.
        return await conn.QueryAsync<CallLog>(
            SqlLoader.GetSql("Transmissions/GetUntranscribedSince.sql"),
            new { Since = sinceUtc.ToUniversalTime().ToString("o") });
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<CallLog> StreamExportRowsAsync(bool includeUntranscribed, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        using var conn = GetConnection();
        // Unbuffered so exporting a large history doesn't hold every row in memory.
        var rows = conn.QueryUnbufferedAsync<CallLog>(
            SqlLoader.GetSql("Transmissions/GetForExport.sql"),
            new { All = includeUntranscribed ? 1 : 0 });
        await foreach (var row in rows.WithCancellation(ct))
        {
            yield return row;
        }
    }

    /// <inheritdoc />
    public async Task<IEnumerable<ActivityBucket>> GetTransmissionHourlyCountsAsync(DateTime sinceUtc)
    {
        using var conn = GetConnection();
        return await conn.QueryAsync<ActivityBucket>(
            SqlLoader.GetSql("Transmissions/GetHourlyCounts.sql"),
            new { Since = sinceUtc.ToUniversalTime().ToString("o") });
    }

    /// <inheritdoc />
    public async Task<TransmissionStats> GetTransmissionStatsAsync(DateTime sinceUtc, DateTime untilUtc, int top, bool detail = false)
    {
        using var conn = GetConnection();
        var since = sinceUtc.ToUniversalTime();
        var until = untilUtc.ToUniversalTime();
        var args = new { Since = since.ToString("o"), Until = until.ToString("o"), Limit = top, ChannelLimit = Math.Min(top, StatsChannelSeriesLimit) };
        var stats = new TransmissionStats
        {
            Summary = await conn.QuerySingleAsync<StatsSummary>(SqlLoader.GetSql("Stats/Summary.sql"), args),
            Channels = (await conn.QueryAsync<ChannelStat>(SqlLoader.GetSql("Stats/Channels.sql"), args)).ToList(),
            Talkgroups = (await conn.QueryAsync<RadioIdStat>(SqlLoader.GetSql("Stats/Talkgroups.sql"), args)).ToList(),
            Sources = (await conn.QueryAsync<RadioIdStat>(SqlLoader.GetSql("Stats/Sources.sql"), args)).ToList(),
            Tones = (await conn.QueryAsync<ToneStat>(SqlLoader.GetSql("Stats/Tones.sql"), args)).ToList(),
        };
        if (!detail) return stats;

        // The window of the same length just before this one, for the change on each tile.
        var prior = new { Since = (since - (until - since)).ToString("o"), Until = args.Since };
        stats.Previous = await conn.QuerySingleAsync<StatsSummary>(SqlLoader.GetSql("Stats/Summary.sql"), prior);
        stats.Series = (await conn.QueryAsync<StatsHour>(SqlLoader.GetSql("Stats/Series.sql"), args)).ToList();
        stats.PreviousSeries = (await conn.QueryAsync<StatsHour>(SqlLoader.GetSql("Stats/Series.sql"), prior)).ToList();
        stats.ChannelSeries = (await conn.QueryAsync<ChannelHour>(SqlLoader.GetSql("Stats/ChannelSeries.sql"), args)).ToList();
        stats.Services = (await conn.QueryAsync<NamedCount>(SqlLoader.GetSql("Stats/Services.sql"), args)).ToList();
        stats.CallTypes = (await conn.QueryAsync<NamedCount>(SqlLoader.GetSql("Stats/CallTypes.sql"), args)).ToList();

        // Every bucket, even an empty one, so the histogram keeps its shape.
        var counts = (await conn.QueryAsync<DurationBucket>(SqlLoader.GetSql("Stats/Durations.sql"), args))
            .ToDictionary(b => b.MinSeconds, b => b.Count);
        stats.Durations = DurationBounds.Select((min, i) => new DurationBucket
        {
            MinSeconds = min,
            MaxSeconds = i + 1 < DurationBounds.Length ? DurationBounds[i + 1] : null,
            Count = counts.GetValueOrDefault(min),
        }).ToList();
        return stats;
    }

    /// <summary>Lower bounds of the transmission length buckets, in seconds; they must match Stats/Durations.sql.</summary>
    private static readonly int[] DurationBounds = { 0, 5, 15, 30, 60, 120 };

    /// <summary>How many of the busiest channels get an hourly series.</summary>
    private const int StatsChannelSeriesLimit = 10;

    /// <inheritdoc />
    public async Task<CallLog?> GetTransmissionByIdAsync(string id)
    {
        using var conn = GetConnection();
        var log = await conn.QueryFirstOrDefaultAsync<CallLog>(SqlLoader.GetSql("Transmissions/GetById.sql"), new { Id = id });
        if (log != null) await WithInsightsAsync(conn, new[] { log });
        return log;
    }

    /// <inheritdoc />
    public Task<IEnumerable<string>> GetTransmissionYearsAsync() =>
        PeriodsWithCallsAsync(null, null, day => new DateOnly(day.Year, 1, 1), "yyyy");

    /// <inheritdoc />
    public async Task<IEnumerable<string>> GetTransmissionMonthsAsync(string year)
    {
        if (LocalDate(year, "1", "1") is not { } start || start.Year == 9999) return [];
        return await PeriodsWithCallsAsync(start, start.AddYears(1), day => new DateOnly(day.Year, day.Month, 1), "MM");
    }

    /// <inheritdoc />
    public async Task<IEnumerable<string>> GetTransmissionDaysAsync(string year, string month)
    {
        if (LocalDate(year, month, "1") is not { } start || start.Year == 9999) return [];
        return await PeriodsWithCallsAsync(start, start.AddMonths(1), day => day, "dd");
    }

    /// <summary>
    /// The local years, months or days in [<paramref name="from"/>, <paramref name="until"/>) that have calls,
    /// newest first. Finds the newest call, then the newest one before that call's period, and so on: one index
    /// lookup per period listed, where grouping the calls themselves reads every one of them.
    /// </summary>
    /// <param name="startOf">The first day of the period a day is in.</param>
    /// <param name="format">How to name a period, given its first day.</param>
    private async Task<IEnumerable<string>> PeriodsWithCallsAsync(DateOnly? from, DateOnly? until, Func<DateOnly, DateOnly> startOf, string format)
    {
        var start = from is { } f ? LocalDays.StartUtc(f) : null;
        var end = until is { } u ? LocalDays.StartUtc(u) : null;
        var periods = new List<string>();
        using var conn = GetConnection();
        while (await conn.ExecuteScalarAsync<string?>(SqlLoader.GetSql("Transmissions/GetNewestBetween.sql"), new { Start = start, End = end }) is { } newest)
        {
            end = newest;
            if (LocalDays.Of(newest) is not { } day) continue; // not a time: skip it
            var first = startOf(day);
            var name = first.ToString(format, CultureInfo.InvariantCulture);
            if (periods.Count == 0 || periods[^1] != name) periods.Add(name);
            // Always further back than the call just found, or this would never finish.
            if (LocalDays.StartUtc(first) is var periodStart && string.CompareOrdinal(periodStart, newest) < 0) end = periodStart;
        }
        return periods;
    }

    private static DateOnly? LocalDate(string year, string month, string day) =>
        int.TryParse(year, out var y) && int.TryParse(month, out var m) && int.TryParse(day, out var d)
        && y is >= 1 and <= 9999 && m is >= 1 and <= 12 && d >= 1 && d <= DateTime.DaysInMonth(y, m)
            ? new DateOnly(y, m, d) : null;

    /// <inheritdoc />
    public async Task<IEnumerable<dynamic>> GetTransmissionChannelsAsync(string year, string month, string day)
    {
        if (LocalDate(year, month, day) is not { } date || date == DateOnly.MaxValue) return [];
        using var conn = GetConnection();
        return await conn.QueryAsync(SqlLoader.GetSql("Transmissions/GetChannels.sql"),
            new { Start = LocalDays.StartUtc(date), End = LocalDays.StartUtc(date.AddDays(1)) });
    }

    /// <inheritdoc />
    public async Task<IEnumerable<CallLog>> GetTransmissionsAsync(string year, string month, string day, string alphaTag, double frequency)
    {
        if (LocalDate(year, month, day) is not { } date || date == DateOnly.MaxValue) return [];
        // The browse tree groups calls by the server's local days.
        var start = LocalDays.StartUtc(date);
        var end = LocalDays.StartUtc(date.AddDays(1));

        using var conn = GetConnection();
        return await WithInsightsAsync(conn, await conn.QueryAsync<CallLog>(SqlLoader.GetSql("Transmissions/GetFiltered.sql"),
            new { Start = start, End = end, AlphaTag = alphaTag, Frequency = frequency }));
    }

    /// <inheritdoc />
    public async Task<IEnumerable<CallLog>> SearchTransmissionsAsync(string query)
    {
        using var conn = GetConnection();
        var searchTerm = $"%{query}%";
        return await WithInsightsAsync(conn, await conn.QueryAsync<CallLog>(SqlLoader.GetSql("Transmissions/Search.sql"), new { Query = searchTerm }));
    }

    /// <inheritdoc />
    public async Task<TransmissionPage> QueryTransmissionsAsync(TransmissionQuery query)
    {
        using var conn = GetConnection();
        var sql = new System.Text.StringBuilder(SqlLoader.GetSql("Transmissions/QueryBase.sql")).Append('\n');
        var where = new List<string>();
        var p = new DynamicParameters();
        var batch = query.Ids is { Count: > 0 };

        if (batch)
        {
            where.Add("t.id IN @Ids");
            p.Add("Ids", query.Ids);
        }
        else
        {
            if (query.Cursor is { } cursor)
            {
                where.Add("(t.timestamp < @CursorTs OR (t.timestamp = @CursorTs AND t.id < @CursorId))");
                p.Add("CursorTs", cursor.Timestamp);
                p.Add("CursorId", cursor.Id);
            }
            if (query.SinceUtc != null)
            {
                where.Add("t.timestamp >= @Since");
                p.Add("Since", query.SinceUtc);
            }
            if (query.UntilUtc != null)
            {
                where.Add("t.timestamp < @Until");
                p.Add("Until", query.UntilUtc);
            }
            if (!string.IsNullOrEmpty(query.Channel))
            {
                where.Add("t.alphaTag = @Channel");
                p.Add("Channel", query.Channel);
            }
            if (query.Frequency is { } freq)
            {
                where.Add("ABS(t.frequency - @Frequency) < 0.0005");
                p.Add("Frequency", freq);
            }
            if (query.Talkgroup is { } tg)
            {
                where.Add("t.targetID = @Talkgroup");
                p.Add("Talkgroup", tg);
            }
            if (query.Source is { } src)
            {
                where.Add("t.sourceID = @Source");
                p.Add("Source", src);
            }
            if (!string.IsNullOrWhiteSpace(query.Search))
            {
                where.Add("(t.transcription LIKE @Query OR t.description LIKE @Query OR t.alphaTag LIKE @Query OR CAST(t.frequency AS TEXT) LIKE @Query)");
                p.Add("Query", $"%{query.Search}%");
            }
            if (query.FavoritesOnly) where.Add("t.isFavorite = 1");
            if (query.TonesOnly)
            {
                where.Add("((t.detectedTone IS NOT NULL AND t.detectedTone != '' AND t.detectedTone != 'EMRG') OR t.id IN (SELECT transmissionId FROM radio_events WHERE type = 'TONE_OUT' AND transmissionId IS NOT NULL))");
            }
            if (query.EmergenciesOnly) where.Add("t.detectedTone = 'EMRG'");
            if (query.IncidentsOnly)
            {
                where.Add("t.id IN (SELECT transmissionId FROM transmission_insights WHERE isIncident = 1)");
            }
        }

        if (where.Count > 0) sql.Append("WHERE ").AppendJoin("\n  AND ", where).Append('\n');
        sql.Append("ORDER BY t.timestamp DESC, t.id DESC");

        var limit = Math.Max(1, query.Limit);
        if (!batch)
        {
            // One extra row tells us whether another page exists without a COUNT.
            sql.Append(" LIMIT @Take");
            p.Add("Take", limit + 1);
        }

        var rows = (await conn.QueryAsync<CallLog>(sql.ToString(), p)).ToList();
        string? next = null;
        if (!batch && rows.Count > limit)
        {
            rows.RemoveRange(limit, rows.Count - limit);
            next = TransmissionCursor.After(rows[^1]).Encode();
        }
        return new TransmissionPage { Items = await WithInsightsAsync(conn, rows), NextCursor = next };
    }

    /// <inheritdoc />
    public async Task<IEnumerable<string>> GetOldestTransmissionIdsAsync(int limit)
    {
        using var conn = GetConnection();
        return await conn.QueryAsync<string>(SqlLoader.GetSql("Transmissions/GetOldest.sql"), new { Limit = limit });
    }

    /// <inheritdoc />
    public async Task DeleteTransmissionAsync(string id)
    {
        using var conn = GetConnection();
        var path = await conn.QueryFirstOrDefaultAsync<string>(SqlLoader.GetSql("Transmissions/GetAudioPath.sql"), new { Id = id });

        // The rows go in one transaction, and the audio only once they are gone: deleting the
        // file first left a call whose audio was missing when a statement failed.
        using (var transaction = conn.BeginTransaction())
        {
            await conn.ExecuteAsync(SqlLoader.GetSql("Transmissions/Delete.sql"), new { Id = id }, transaction);
            transaction.Commit();
        }

        if (!string.IsNullOrEmpty(path))
        {
            var fullPath = Path.Combine(_dataDir, "recordings", path);
            if (File.Exists(fullPath)) 
            {
                try { File.Delete(fullPath); } 
                catch (Exception ex) { _logger.LogError(ex, "Failed to delete audio file {Path}", fullPath); }
            }
        }
    }

    /// <inheritdoc />
    public async Task<IEnumerable<CallLog>> GetFavoritesAsync()
    {
        using var conn = GetConnection();
        return await WithInsightsAsync(conn, await conn.QueryAsync<CallLog>(SqlLoader.GetSql("Transmissions/GetFavorites.sql")));
    }

    /// <inheritdoc />
    public async Task SetFavoriteAsync(string id, bool isFavorite)
    {
        using var conn = GetConnection();
        await conn.ExecuteAsync("UPDATE transmissions SET isFavorite = @IsFavorite WHERE id = @Id", new { IsFavorite = isFavorite ? 1 : 0, Id = id });
    }

    /// <inheritdoc />
    public async Task ClearHistoryAsync()
    {
        using var conn = GetConnection();
        // Incident summaries are built from the calls, and events keep their own history but
        // must not point at calls that are gone.
        using (var transaction = conn.BeginTransaction())
        {
            await conn.ExecuteAsync(@"
                DELETE FROM transmission_insights;
                DELETE FROM incident_summaries;
                DELETE FROM unit_statuses;
                UPDATE radio_events SET transmissionId = NULL WHERE transmissionId IS NOT NULL;
                DELETE FROM transmissions;", transaction: transaction);
            transaction.Commit();
        }

        // Delete all audio files
        var recordingsDir = Path.Combine(_dataDir, "recordings");
        if (Directory.Exists(recordingsDir))
        {
            var files = Directory.GetFiles(recordingsDir);
            foreach (var file in files)
            {
                try { File.Delete(file); } catch (Exception ex) { _logger.LogDebug(ex, "Failed to delete audio file during history clear: {Path}", file); }
            }
        }
    }
}
