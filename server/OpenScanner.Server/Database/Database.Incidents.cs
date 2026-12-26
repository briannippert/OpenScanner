using Dapper;
using Microsoft.Data.Sqlite;
using OpenScanner.Server.Models;
using Microsoft.Extensions.Configuration;
using OpenScanner.Server.Interfaces;

namespace OpenScanner.Server;

// What the AI found in calls: insights, the call map and incident summaries.
public partial class Database
{
    /// <summary>
    /// Attaches the stored AI analysis to each log that was classed as an incident, so calls
    /// loaded from history show the same call type and summary as ones that arrived live.
    /// Routine-chatter rows are left off: the client only shows incidents.
    /// </summary>
    private static async Task<List<CallLog>> WithInsightsAsync(System.Data.IDbConnection conn, IEnumerable<CallLog> logs)
    {
        var list = logs.ToList();
        var byId = new Dictionary<string, CallLog>(list.Count);
        foreach (var log in list) byId[log.Id] = log;
        // Chunked to stay well under SQLite's bound-parameter limit.
        foreach (var ids in byId.Keys.Chunk(500))
        {
            var insights = await conn.QueryAsync<TransmissionInsight>(SqlLoader.GetSql("Insights/GetIncidentsByIds.sql"), new { Ids = ids });
            foreach (var insight in insights)
            {
                if (byId.TryGetValue(insight.TransmissionId, out var log)) log.Insight = insight;
            }
        }
        return list;
    }

    /// <inheritdoc />
    public async Task SaveInsightAsync(TransmissionInsight insight)
    {
        using var conn = GetConnection();
        await conn.ExecuteAsync(SqlLoader.GetSql("Insights/Upsert.sql"), insight);
    }

    /// <inheritdoc />
    public async Task<TransmissionInsight?> GetInsightAsync(string transmissionId)
    {
        using var conn = GetConnection();
        return await conn.QueryFirstOrDefaultAsync<TransmissionInsight>(SqlLoader.GetSql("Insights/GetById.sql"), new { Id = transmissionId });
    }

    /// <inheritdoc />
    public async Task<IEnumerable<MapCall>> GetMapCallsAsync(MapCallFilter filter)
    {
        using var conn = GetConnection();
        var sql = SqlLoader.GetSql("Insights/GetMapCalls.sql");
        var p = new DynamicParameters();
        p.Add("Since", filter.SinceUtc);
        p.Add("Until", filter.UntilUtc);
        if (filter.LocatedOnly)
        {
            sql += "  AND i.lat IS NOT NULL AND i.lon IS NOT NULL\n";
        }
        if (filter.CallTypes is { Count: > 0 })
        {
            sql += "  AND i.callType IN @CallTypes\n";
            p.Add("CallTypes", filter.CallTypes);
        }
        if (!string.IsNullOrWhiteSpace(filter.Service))
        {
            sql += "  AND i.service = @Service\n";
            p.Add("Service", filter.Service);
        }
        sql += "ORDER BY t.timestamp DESC LIMIT @Limit";
        p.Add("Limit", Math.Clamp(filter.Limit, 1, 5000));
        return await conn.QueryAsync<MapCall>(sql, p);
    }

    /// <inheritdoc />
    public async Task<IEnumerable<CallLog>> GetUnanalyzedAsync(int limit, string? sinceUtc = null)
    {
        using var conn = GetConnection();
        return await conn.QueryAsync<CallLog>(SqlLoader.GetSql("Insights/GetUnanalyzed.sql"), new { Limit = limit, Since = sinceUtc });
    }

    /// <inheritdoc />
    public async Task<int> CountUnanalyzedAsync(string? sinceUtc = null)
    {
        using var conn = GetConnection();
        return await conn.ExecuteScalarAsync<int>(SqlLoader.GetSql("Insights/CountUnanalyzed.sql"), new { Since = sinceUtc });
    }

    /// <inheritdoc />
    public async Task<IEnumerable<IncidentCandidate>> FindIncidentCandidatesAsync(double? lat, double? lon, double boxDegrees, string sinceUtc, string untilUtc, string excludeTransmissionId)
    {
        using var conn = GetConnection();
        // Longitude degrees shrink with latitude; widen the box so it still covers the radius.
        var lonBox = boxDegrees / Math.Max(0.01, Math.Cos((lat ?? 0) * Math.PI / 180.0));
        return await conn.QueryAsync<IncidentCandidate>(SqlLoader.GetSql("Insights/FindIncidentCandidates.sql"), new
        {
            MinLat = lat - boxDegrees,
            MaxLat = lat + boxDegrees,
            MinLon = lon - lonBox,
            MaxLon = lon + lonBox,
            Since = sinceUtc,
            Until = untilUtc,
            ExcludeId = excludeTransmissionId,
        });
    }

    /// <inheritdoc />
    public async Task<IEnumerable<ChannelHistoryCall>> GetChannelHistoryAsync(string alphaTag, double frequency, string sinceUtc, string untilUtc, string excludeTransmissionId, int limit)
    {
        using var conn = GetConnection();
        return await conn.QueryAsync<ChannelHistoryCall>(SqlLoader.GetSql("Insights/GetChannelHistory.sql"), new
        {
            AlphaTag = alphaTag,
            Frequency = frequency,
            Since = sinceUtc,
            Until = untilUtc,
            ExcludeId = excludeTransmissionId,
            Limit = limit,
        });
    }

    /// <inheritdoc />
    public async Task<IEnumerable<AddressCount>> GetChannelStreetsAsync(string alphaTag, double frequency, string sinceUtc)
    {
        using var conn = GetConnection();
        return await conn.QueryAsync<AddressCount>(SqlLoader.GetSql("Insights/GetChannelStreets.sql"),
            new { AlphaTag = alphaTag, Frequency = frequency, Since = sinceUtc });
    }

    /// <inheritdoc />
    public async Task<IEnumerable<IncidentCallRow>> GetIncidentCallsAsync(string incidentId, int limit)
    {
        using var conn = GetConnection();
        return await conn.QueryAsync<IncidentCallRow>(SqlLoader.GetSql("Insights/GetIncidentCalls.sql"),
            new { IncidentId = incidentId, Limit = limit });
    }

    private static readonly System.Text.Json.JsonSerializerOptions SummaryJson = new(System.Text.Json.JsonSerializerDefaults.Web);

    // Row shape of incident_summaries: units and timeline are stored as JSON.
    private sealed class IncidentSummaryRow
    {
        public string IncidentId { get; set; } = string.Empty;
        public string? Headline { get; set; }
        public string? Summary { get; set; }
        public string? CallType { get; set; }
        public string? Status { get; set; }
        public string? Units { get; set; }
        public string? Timeline { get; set; }
        public int Omitted { get; set; }
        public int CallCount { get; set; }
        public string UpdatedAt { get; set; } = string.Empty;
    }

    private static T ParseJsonOr<T>(string? json, T fallback)
    {
        if (string.IsNullOrWhiteSpace(json)) return fallback;
        try { return System.Text.Json.JsonSerializer.Deserialize<T>(json, SummaryJson) ?? fallback; }
        catch (System.Text.Json.JsonException) { return fallback; }
    }

    /// <inheritdoc />
    public async Task SaveIncidentSummaryAsync(IncidentSummary summary)
    {
        using var conn = GetConnection();
        await conn.ExecuteAsync(SqlLoader.GetSql("Insights/UpsertIncidentSummary.sql"), new
        {
            summary.IncidentId,
            summary.Headline,
            summary.Summary,
            summary.CallType,
            summary.Status,
            Units = System.Text.Json.JsonSerializer.Serialize(summary.Units, SummaryJson),
            Timeline = System.Text.Json.JsonSerializer.Serialize(summary.Timeline, SummaryJson),
            summary.Omitted,
            summary.CallCount,
            summary.UpdatedAt,
        });
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<string, IncidentSummary>> GetIncidentSummariesAsync(IEnumerable<string> incidentIds)
    {
        var result = new Dictionary<string, IncidentSummary>();
        var ids = incidentIds.Where(id => !string.IsNullOrEmpty(id)).Distinct().ToList();
        if (ids.Count == 0) return result;
        using var conn = GetConnection();
        // Chunked to stay well under SQLite's bound-parameter limit.
        foreach (var chunk in ids.Chunk(500))
        {
            var rows = await conn.QueryAsync<IncidentSummaryRow>(SqlLoader.GetSql("Insights/GetIncidentSummaries.sql"), new { Ids = chunk });
            foreach (var r in rows)
            {
                result[r.IncidentId] = new IncidentSummary
                {
                    IncidentId = r.IncidentId,
                    Headline = r.Headline,
                    Summary = r.Summary,
                    CallType = r.CallType,
                    Status = r.Status,
                    Units = ParseJsonOr(r.Units, new List<string>()),
                    Timeline = ParseJsonOr(r.Timeline, new List<IncidentTimelineEntry>()),
                    Omitted = r.Omitted,
                    CallCount = r.CallCount,
                    UpdatedAt = r.UpdatedAt,
                };
            }
        }
        foreach (var units in (await GetIncidentUnitsAsync(result.Keys)).GroupBy(u => u.IncidentId!))
        {
            var summary = result[units.Key];
            summary.UnitStatuses = units.Select(u => new IncidentUnit(u.Unit, u.Status, u.Timestamp)).ToList();
            // Police may still be there after the last fire unit leaves.
            if (!units.First().WithPolice) summary.Status = Services.UnitBoard.IncidentStatus(summary.Status, units.ToList());
        }
        return result;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<UnitStatusRow>> GetUnitBoardAsync(string alphaTag, double frequency, string sinceUtc, string untilUtc)
    {
        using var conn = GetConnection();
        return (await conn.QueryAsync<UnitStatusRow>(SqlLoader.GetSql("Insights/GetUnitBoard.sql"),
            new { AlphaTag = alphaTag, Frequency = frequency, Since = sinceUtc, Until = untilUtc })).ToList();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<UnitStatusRow>> GetIncidentUnitsAsync(IEnumerable<string> incidentIds, string? untilUtc = null)
    {
        var result = new List<UnitStatusRow>();
        using var conn = GetConnection();
        // Chunked to stay well under SQLite's bound-parameter limit.
        foreach (var ids in incidentIds.Where(id => !string.IsNullOrEmpty(id)).Distinct().Chunk(500))
            result.AddRange(await conn.QueryAsync<UnitStatusRow>(SqlLoader.GetSql("Insights/GetIncidentUnits.sql"), new { Ids = ids, Until = untilUtc ?? "9999" }));
        return result;
    }

    /// <inheritdoc />
    public async Task SaveUnitStatusesAsync(string transmissionId, IReadOnlyList<UnitStatusRow> rows)
    {
        using var conn = GetConnection();
        using var transaction = conn.BeginTransaction();
        await conn.ExecuteAsync("DELETE FROM unit_statuses WHERE transmissionId = @Id", new { Id = transmissionId }, transaction);
        await conn.ExecuteAsync("INSERT INTO unit_statuses (transmissionId, alphaTag, frequency, unit, status, incidentId, timestamp) " +
            "VALUES (@TransmissionId, @AlphaTag, @Frequency, @Unit, @Status, @IncidentId, @Timestamp)", rows, transaction);
        transaction.Commit();
    }

    /// <inheritdoc />
    public async Task<IEnumerable<UngroupedIncident>> GetUngroupedIncidentsAsync()
    {
        using var conn = GetConnection();
        return await conn.QueryAsync<UngroupedIncident>(SqlLoader.GetSql("Insights/GetUngrouped.sql"));
    }

    /// <inheritdoc />
    public async Task SetIncidentIdAsync(string transmissionId, string incidentId)
    {
        using var conn = GetConnection();
        await conn.ExecuteAsync("UPDATE transmission_insights SET incidentId = @IncidentId WHERE transmissionId = @Id",
            new { IncidentId = incidentId, Id = transmissionId });
    }

    /// <inheritdoc />
    public async Task MoveToIncidentAsync(string transmissionId, string incidentId)
    {
        using var conn = GetConnection();
        using var transaction = conn.BeginTransaction();
        var ids = new { IncidentId = incidentId, Id = transmissionId };
        await conn.ExecuteAsync("UPDATE transmission_insights SET incidentId = @IncidentId WHERE transmissionId = @Id", ids, transaction);
        await conn.ExecuteAsync("UPDATE unit_statuses SET incidentId = @IncidentId WHERE transmissionId = @Id", ids, transaction);
        transaction.Commit();
    }
}
