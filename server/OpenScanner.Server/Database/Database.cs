using Dapper;
using Microsoft.Data.Sqlite;
using OpenScanner.Server.Models;
using Microsoft.Extensions.Configuration;
using OpenScanner.Server.Interfaces;

namespace OpenScanner.Server;

/// <summary>
/// SQLite implementation of the database interface.
/// </summary>
public class Database : IDatabase
{
    private readonly string _connectionString;
    private readonly string _dataDir;
    private readonly ILogger<Database> _logger;
    private readonly IConfiguration _configuration;

    /// <summary>
    /// Initializes a new instance of the <see cref="Database"/> class.
    /// </summary>
    /// <param name="configuration">Application configuration.</param>
    /// <param name="logger">Logger instance.</param>
    public Database(IConfiguration configuration, ILogger<Database> logger)
    {
        _configuration = configuration;
        _logger = logger;
        var root = Directory.GetCurrentDirectory();
        
        var configDataDir = configuration["Database:DataDir"];
        if (!string.IsNullOrEmpty(configDataDir))
        {
            _dataDir = Path.IsPathRooted(configDataDir) ? configDataDir : Path.GetFullPath(Path.Combine(root, configDataDir));
        }
        else
        {
            _dataDir = AppPaths.DataDir;
        }

        var configConnString = configuration.GetConnectionString("DefaultConnection");
        if (!string.IsNullOrEmpty(configConnString))
        {
            _connectionString = configConnString;
            
            if (_connectionString.StartsWith("Data Source=", StringComparison.OrdinalIgnoreCase))
            {
                var path = _connectionString.Substring("Data Source=".Length).Split(';')[0];
                if (!string.IsNullOrEmpty(path) && path != ":memory:")
                {
                    var dir = Path.GetDirectoryName(Path.GetFullPath(path));
                    if (dir != null) _dataDir = dir;
                }
            }
        }
        else
        {
            if (!Directory.Exists(_dataDir)) Directory.CreateDirectory(_dataDir);
            _connectionString = $"Data Source={Path.Combine(_dataDir, "openscanner.db")}";
        }
        
        Initialize();
    }

    private void Initialize()
    {
        using var conn = GetConnection();
        // Enable Write-Ahead Logging so readers and a single writer don't block
        // each other. This is a persistent property of the database file, so
        // setting it once here applies to every subsequent connection. Without
        // it, the constant transmission writes serialize against user-triggered
        // writes (e.g. saving an alias) and surface as "database is locked".
        conn.Execute("PRAGMA journal_mode=WAL;");

        var sql = SqlLoader.GetSql("Initialize.sql");
        conn.Execute(sql);
        
        try { conn.Execute("ALTER TABLE transmissions ADD COLUMN transcription TEXT;"); } catch (Exception ex) { _logger.LogDebug(ex, "Migration skip: transcription column already exists or failed"); }
        try { conn.Execute("ALTER TABLE transmissions ADD COLUMN sourceID INTEGER;"); } catch (Exception ex) { _logger.LogDebug(ex, "Migration skip: sourceID column already exists or failed"); }
        try { conn.Execute("ALTER TABLE transmissions ADD COLUMN targetID INTEGER;"); } catch (Exception ex) { _logger.LogDebug(ex, "Migration skip: targetID column already exists or failed"); }
        try { conn.Execute("ALTER TABLE transmissions ADD COLUMN detectedTone TEXT;"); } catch (Exception ex) { _logger.LogDebug(ex, "Migration skip: detectedTone column already exists or failed"); }
        try { conn.Execute("ALTER TABLE channels ADD COLUMN lat REAL;"); } catch (Exception ex) { _logger.LogDebug(ex, "Migration skip: lat column already exists or failed"); }
        try { conn.Execute("ALTER TABLE channels ADD COLUMN lon REAL;"); } catch (Exception ex) { _logger.LogDebug(ex, "Migration skip: lon column already exists or failed"); }
        try { conn.Execute("ALTER TABLE channels ADD COLUMN range REAL;"); } catch (Exception ex) { _logger.LogDebug(ex, "Migration skip: range column already exists or failed"); }
        try { conn.Execute("ALTER TABLE channels ADD COLUMN avoid INTEGER DEFAULT 0;"); } catch (Exception ex) { _logger.LogDebug(ex, "Migration skip: avoid column already exists or failed"); }
        try { conn.Execute("ALTER TABLE channels ADD COLUMN dmrSlot INTEGER;"); } catch (Exception ex) { _logger.LogDebug(ex, "Migration skip: dmrSlot column already exists or failed"); }
        try { conn.Execute("ALTER TABLE channels ADD COLUMN dmrColorCode INTEGER;"); } catch (Exception ex) { _logger.LogDebug(ex, "Migration skip: dmrColorCode column already exists or failed"); }
        try { conn.Execute("ALTER TABLE channels ADD COLUMN dmrTalkgroup INTEGER;"); } catch (Exception ex) { _logger.LogDebug(ex, "Migration skip: dmrTalkgroup column already exists or failed"); }
        try { conn.Execute("ALTER TABLE transmissions ADD COLUMN isFavorite INTEGER DEFAULT 0;"); } catch (Exception ex) { _logger.LogDebug(ex, "Migration skip: isFavorite column already exists or failed"); }
        // Every history, activity and statistics query filters or sorts on timestamp.
        try { conn.Execute("CREATE INDEX IF NOT EXISTS idx_transmissions_timestamp ON transmissions(timestamp);"); } catch (Exception ex) { _logger.LogWarning(ex, "Could not create the transmissions timestamp index"); }
        // Keyset paging for GET /api/transmissions orders by (timestamp, id).
        try { conn.Execute("CREATE INDEX IF NOT EXISTS idx_transmissions_ts_id ON transmissions(timestamp, id);"); } catch (Exception ex) { _logger.LogWarning(ex, "Could not create the transmissions paging index"); }
        // Per-channel history (browse by day, channel filter).
        try { conn.Execute("CREATE INDEX IF NOT EXISTS idx_transmissions_channel_ts ON transmissions(alphaTag, timestamp);"); } catch (Exception ex) { _logger.LogWarning(ex, "Could not create the transmissions channel index"); }
        // Starred rows are few; a partial index keeps the favorites list from scanning the table.
        try { conn.Execute("CREATE INDEX IF NOT EXISTS idx_transmissions_fav ON transmissions(timestamp) WHERE isFavorite = 1;"); } catch (Exception ex) { _logger.LogWarning(ex, "Could not create the transmissions favorites index"); }
        try { conn.Execute("ALTER TABLE transmissions ADD COLUMN speakerChain TEXT;"); } catch (Exception ex) { _logger.LogDebug(ex, "Migration skip: speakerChain column already exists or failed"); }
        try { conn.Execute("ALTER TABLE channels ADD COLUMN sdrDeviceId TEXT;"); } catch (Exception ex) { _logger.LogDebug(ex, "Migration skip: sdrDeviceId column already exists or failed"); }
        try { conn.Execute("ALTER TABLE channels ADD COLUMN city TEXT;"); } catch (Exception ex) { _logger.LogDebug(ex, "Migration skip: city column already exists or failed"); }
        try { conn.Execute("ALTER TABLE channels ADD COLUMN state TEXT;"); } catch (Exception ex) { _logger.LogDebug(ex, "Migration skip: state column already exists or failed"); }
        try { conn.Execute("ALTER TABLE channels ADD COLUMN bandwidth TEXT;"); } catch (Exception ex) { _logger.LogDebug(ex, "Migration skip: bandwidth column already exists or failed"); }
        try { conn.Execute("ALTER TABLE channels ADD COLUMN encryptionKeys TEXT;"); } catch (Exception ex) { _logger.LogDebug(ex, "Migration skip: encryptionKeys column already exists or failed"); }
        try { conn.Execute("ALTER TABLE transmission_insights ADD COLUMN incidentId TEXT;"); } catch (Exception ex) { _logger.LogDebug(ex, "Migration skip: incidentId column already exists or failed"); }
        try { conn.Execute("ALTER TABLE transmission_insights ADD COLUMN relatedCallId TEXT;"); } catch (Exception ex) { _logger.LogDebug(ex, "Migration skip: relatedCallId column already exists or failed"); }
        try { conn.Execute("CREATE INDEX IF NOT EXISTS idx_insights_incident ON transmission_insights(incidentId);"); } catch (Exception ex) { _logger.LogWarning(ex, "Could not create the insights incident index"); }

        conn.Execute(@"
            CREATE TABLE IF NOT EXISTS fire_tones (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT,
                frequencyA REAL,
                frequencyB REAL,
                description TEXT
            );
        ");

        conn.Execute(@"
            CREATE TABLE IF NOT EXISTS radio_events (
                id TEXT PRIMARY KEY,
                timestamp TEXT,
                type TEXT,
                label TEXT,
                frequency REAL,
                alphaTag TEXT,
                toneA REAL,
                toneB REAL,
                unitId INTEGER,
                transmissionId TEXT
            );
        ");
        // The tone-out filter looks transmissions up by the event that references them.
        try { conn.Execute("CREATE INDEX IF NOT EXISTS idx_radio_events_tx ON radio_events(transmissionId);"); } catch (Exception ex) { _logger.LogWarning(ex, "Could not create the radio events transmission index"); }

        conn.Execute(@"
            CREATE TABLE IF NOT EXISTS settings (
                key TEXT PRIMARY KEY,
                value TEXT
            );
        ");

        var settingsCount = conn.ExecuteScalar<int>("SELECT count(*) FROM settings WHERE key = 'EnableTranscription'");
        if (settingsCount == 0)
        {
            conn.Execute("INSERT INTO settings (key, value) VALUES ('EnableTranscription', 'true')");
        }

        var threadsCount = conn.ExecuteScalar<int>("SELECT count(*) FROM settings WHERE key = 'TranscriptionThreads'");
        if (threadsCount == 0)
        {
            // Number of concurrent transcription processes. Default to 1: with a
            // large accuracy-first model each run already uses all CPU cores
            // (whisper -t), so running several at once just makes each slower.
            conn.Execute("INSERT INTO settings (key, value) VALUES ('TranscriptionThreads', '1')");
        }

        // Whisper model, managed from the web-app settings. The server downloads
        // the ggml weights on demand when this changes.
        var modelCount = conn.ExecuteScalar<int>("SELECT count(*) FROM settings WHERE key = 'TranscriptionModel'");
        if (modelCount == 0)
        {
            conn.Execute("INSERT INTO settings (key, value) VALUES ('TranscriptionModel', 'large-v3-turbo-q5_0')");
        }

        // AI call analysis (remote WhisperServer /transmission). Off until the user
        // enables it; the settings UI only offers it when the server supports it.
        var aiCount = conn.ExecuteScalar<int>("SELECT count(*) FROM settings WHERE key = 'AiFeaturesEnabled'");
        if (aiCount == 0)
        {
            conn.Execute("INSERT INTO settings (key, value) VALUES ('AiFeaturesEnabled', 'false')");
        }

        // PowerDMS department slug, managed from the web-app settings.
        var powerDmsCount = conn.ExecuteScalar<int>("SELECT count(*) FROM settings WHERE key = 'PowerDmsDepartment'");
        if (powerDmsCount == 0)
        {
            conn.Execute("INSERT INTO settings (key, value) VALUES ('PowerDmsDepartment', '')");
        }
    }

    /// <inheritdoc />
    public SqliteConnection GetConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        // busy_timeout is per-connection-handle and resets when a pooled handle
        // is reused, so set it on every open. Any transient SQLITE_BUSY now waits
        // up to 5s for the lock instead of failing immediately.
        using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA busy_timeout=5000;";
        pragma.ExecuteNonQuery();
        return conn;
    }

    /// <inheritdoc />
    public async Task<IEnumerable<Channel>> GetAllChannelsAsync()
    {
        using var conn = GetConnection();
        return await conn.QueryAsync<Channel>(SqlLoader.GetSql("Channels/GetAll.sql"));
    }

    /// <inheritdoc />
    public async Task<Channel?> GetChannelByFrequencyAsync(double frequency)
    {
        using var conn = GetConnection();
        return await conn.QueryFirstOrDefaultAsync<Channel>(SqlLoader.GetSql("Channels/GetByFrequency.sql"), new { Frequency = frequency });
    }

    /// <inheritdoc />
    public async Task<IEnumerable<Channel>> GetChannelsNearAsync(double lat, double lon)
    {
        using var conn = GetConnection();
        var all = await conn.QueryAsync<Channel>(SqlLoader.GetSql("Channels/GetWithGps.sql"));
        
        return all.Where(c => 
        {
            if (!c.Lat.HasValue || !c.Lon.HasValue) return false;
            double distance = CalculateDistance(lat, lon, c.Lat.Value, c.Lon.Value);
            return distance <= (c.Range ?? 25);
        }).OrderBy(c => c.Frequency);
    }

    private double CalculateDistance(double lat1, double lon1, double lat2, double lon2)
    {
        var d1 = lat1 * (Math.PI / 180.0);
        var num1 = lon1 * (Math.PI / 180.0);
        var d2 = lat2 * (Math.PI / 180.0);
        var num2 = lon2 * (Math.PI / 180.0) - num1;
        var d3 = Math.Pow(Math.Sin((d2 - d1) / 2.0), 2.0) + Math.Cos(d1) * Math.Cos(d2) * Math.Pow(Math.Sin(num2 / 2.0), 2.0);
        return 6376500.0 * (2.0 * Math.Atan2(Math.Sqrt(d3), Math.Sqrt(1.0 - d3))) * 0.000621371;
    }

    /// <inheritdoc />
    public async Task<int> AddChannelAsync(Channel channel)
    {
        using var conn = GetConnection();
        return await conn.ExecuteScalarAsync<int>(SqlLoader.GetSql("Channels/Insert.sql"), channel);
    }

    /// <inheritdoc />
    public async Task UpdateChannelAsync(Channel channel)
    {
        using var conn = GetConnection();
        await conn.ExecuteAsync(SqlLoader.GetSql("Channels/Update.sql"), channel);
    }

    /// <inheritdoc />
    public async Task DeleteChannelAsync(int id)
    {
        using var conn = GetConnection();
        await conn.ExecuteAsync(SqlLoader.GetSql("Channels/Delete.sql"), new { Id = id });
    }

    /// <inheritdoc />
    public async Task<IEnumerable<RadioAlias>> GetAliasesAsync()
    {
        using var conn = GetConnection();
        return await conn.QueryAsync<RadioAlias>(SqlLoader.GetSql("Aliases/GetAll.sql"));
    }

    /// <inheritdoc />
    public async Task<int> AddAliasAsync(RadioAlias alias)
    {
        using var conn = GetConnection();
        return await conn.ExecuteScalarAsync<int>(SqlLoader.GetSql("Aliases/Insert.sql"), alias);
    }

    /// <inheritdoc />
    public async Task UpdateAliasAsync(RadioAlias alias)
    {
        using var conn = GetConnection();
        await conn.ExecuteAsync(SqlLoader.GetSql("Aliases/Update.sql"), alias);
    }

    /// <inheritdoc />
    public async Task DeleteAliasAsync(int id)
    {
        using var conn = GetConnection();
        await conn.ExecuteAsync(SqlLoader.GetSql("Aliases/Delete.sql"), new { Id = id });
    }

    /// <inheritdoc />
    public async Task<int> ImportAliasesAsync(IEnumerable<RadioAlias> aliases)
    {
        var list = aliases?.Where(a => !string.IsNullOrWhiteSpace(a.Name)).ToList() ?? new List<RadioAlias>();
        if (list.Count == 0) return 0;
        using var conn = GetConnection();
        // ON CONFLICT DO NOTHING means conflicting rows affect 0; the sum is the number
        // of blanks actually filled.
        return await conn.ExecuteAsync(SqlLoader.GetSql("Aliases/InsertIfAbsent.sql"), list);
    }

    /// <inheritdoc />
    public async Task<IEnumerable<AliasCandidate>> GetAliasCandidatesAsync(int days)
    {
        using var conn = GetConnection();
        var window = $"-{Math.Max(1, days)} days";
        return await conn.QueryAsync<AliasCandidate>(SqlLoader.GetSql("Aliases/Candidates.sql"), new { Window = window });
    }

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
    public async Task<TransmissionStats> GetTransmissionStatsAsync(DateTime sinceUtc, int top)
    {
        using var conn = GetConnection();
        var args = new { Since = sinceUtc.ToUniversalTime().ToString("o"), Limit = top };
        return new TransmissionStats
        {
            Summary = await conn.QuerySingleAsync<StatsSummary>(SqlLoader.GetSql("Stats/Summary.sql"), args),
            Channels = (await conn.QueryAsync<ChannelStat>(SqlLoader.GetSql("Stats/Channels.sql"), args)).ToList(),
            Talkgroups = (await conn.QueryAsync<RadioIdStat>(SqlLoader.GetSql("Stats/Talkgroups.sql"), args)).ToList(),
            Sources = (await conn.QueryAsync<RadioIdStat>(SqlLoader.GetSql("Stats/Sources.sql"), args)).ToList(),
            Tones = (await conn.QueryAsync<ToneStat>(SqlLoader.GetSql("Stats/Tones.sql"), args)).ToList(),
        };
    }

    /// <inheritdoc />
    public async Task<CallLog?> GetTransmissionByIdAsync(string id)
    {
        using var conn = GetConnection();
        var log = await conn.QueryFirstOrDefaultAsync<CallLog>(SqlLoader.GetSql("Transmissions/GetById.sql"), new { Id = id });
        if (log != null) await WithInsightsAsync(conn, new[] { log });
        return log;
    }

    /// <inheritdoc />
    public async Task<IEnumerable<string>> GetTransmissionYearsAsync()
    {
        using var conn = GetConnection();
        return await conn.QueryAsync<string>(SqlLoader.GetSql("Transmissions/GetYears.sql"));
    }

    /// <inheritdoc />
    public async Task<IEnumerable<string>> GetTransmissionMonthsAsync(string year)
    {
        using var conn = GetConnection();
        return await conn.QueryAsync<string>(SqlLoader.GetSql("Transmissions/GetMonths.sql"), new { Year = year });
    }

    /// <inheritdoc />
    public async Task<IEnumerable<string>> GetTransmissionDaysAsync(string year, string month)
    {
        using var conn = GetConnection();
        return await conn.QueryAsync<string>(SqlLoader.GetSql("Transmissions/GetDays.sql"), new { Year = year, Month = month });
    }

    /// <inheritdoc />
    public async Task<IEnumerable<dynamic>> GetTransmissionChannelsAsync(string year, string month, string day)
    {
        using var conn = GetConnection();
        return await conn.QueryAsync(SqlLoader.GetSql("Transmissions/GetChannels.sql"), new { Year = year, Month = month, Day = day });
    }

    /// <inheritdoc />
    public async Task<IEnumerable<CallLog>> GetTransmissionsAsync(string year, string month, string day, string alphaTag, double frequency)
    {
        if (!int.TryParse(year, out var y) || !int.TryParse(month, out var m) || !int.TryParse(day, out var d)
            || y < 1 || m is < 1 or > 12 || d < 1 || d > DateTime.DaysInMonth(y, m))
        {
            return Enumerable.Empty<CallLog>();
        }
        // The browse tree groups days by server local time (strftime 'localtime'),
        // so the day's bounds are local midnights converted to UTC.
        var startLocal = new DateTime(y, m, d, 0, 0, 0, DateTimeKind.Local);
        var start = startLocal.ToUniversalTime().ToString("o");
        var end = startLocal.AddDays(1).ToUniversalTime().ToString("o");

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
        if (!string.IsNullOrEmpty(path))
        {
            var fullPath = Path.Combine(_dataDir, "recordings", path);
            if (File.Exists(fullPath)) 
            {
                try { File.Delete(fullPath); } 
                catch (Exception ex) { _logger.LogError(ex, "Failed to delete audio file {Path}", fullPath); }
            }
        }
        await conn.ExecuteAsync(SqlLoader.GetSql("Transmissions/Delete.sql"), new { Id = id });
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
        await conn.ExecuteAsync("DELETE FROM transmission_insights; DELETE FROM transmissions;");
        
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

    /// <inheritdoc />
    public async Task<IEnumerable<FireToneSet>> GetAllFireTonesAsync()
    {
        using var conn = GetConnection();
        return await conn.QueryAsync<FireToneSet>("SELECT * FROM fire_tones");
    }

    /// <inheritdoc />
    public async Task<int> AddFireToneAsync(FireToneSet tone)
    {
        using var conn = GetConnection();
        return await conn.ExecuteScalarAsync<int>("INSERT INTO fire_tones (name, frequencyA, frequencyB, description) VALUES (@Name, @FrequencyA, @FrequencyB, @Description); SELECT last_insert_rowid();", tone);
    }

    /// <inheritdoc />
    public async Task UpdateFireToneAsync(FireToneSet tone)
    {
        using var conn = GetConnection();
        await conn.ExecuteAsync("UPDATE fire_tones SET name=@Name, frequencyA=@FrequencyA, frequencyB=@FrequencyB, description=@Description WHERE id=@Id", tone);
    }

    /// <inheritdoc />
    public async Task DeleteFireToneAsync(int id)
    {
        using var conn = GetConnection();
        await conn.ExecuteAsync("DELETE FROM fire_tones WHERE id=@Id", new { Id = id });
    }

    /// <inheritdoc />
    public async Task AddRadioEventAsync(RadioEvent e)
    {
        using var conn = GetConnection();
        await conn.ExecuteAsync(
            @"INSERT INTO radio_events (id, timestamp, type, label, frequency, alphaTag, toneA, toneB, unitId, transmissionId)
              VALUES (@Id, @Timestamp, @Type, @Label, @Frequency, @AlphaTag, @ToneA, @ToneB, @UnitId, @TransmissionId)",
            e);
    }

    /// <inheritdoc />
    public async Task<IEnumerable<RadioEvent>> GetRadioEventsAsync(int limit = 100)
    {
        using var conn = GetConnection();
        return await conn.QueryAsync<RadioEvent>(
            "SELECT * FROM radio_events ORDER BY timestamp DESC LIMIT @Limit", new { Limit = limit });
    }

    /// <inheritdoc />
    public async Task ClearRadioEventsAsync()
    {
        using var conn = GetConnection();
        await conn.ExecuteAsync("DELETE FROM radio_events");
    }

    /// <inheritdoc />
    public async Task SetChannelSdrDeviceAsync(IEnumerable<int> channelIds, string? deviceId)
    {
        using var conn = GetConnection();
        await conn.ExecuteAsync(
            "UPDATE channels SET sdrDeviceId = @DeviceId WHERE id IN @Ids",
            new { DeviceId = deviceId, Ids = channelIds.ToArray() });
    }

    /// <inheritdoc />
    public async Task<IEnumerable<SdrDeviceConfig>> GetSdrDevicesAsync()
    {
        using var conn = GetConnection();
        return await conn.QueryAsync<SdrDeviceConfig>(
            "SELECT id, label, serial, product, enabled, ppm, gainAnalog, gainDigital, gainMixed, sortOrder " +
            "FROM sdr_devices ORDER BY sortOrder, id");
    }

    /// <inheritdoc />
    public async Task UpsertSdrDeviceAsync(SdrDeviceConfig device)
    {
        using var conn = GetConnection();
        await conn.ExecuteAsync(@"
            INSERT INTO sdr_devices (id, label, serial, product, enabled, ppm, gainAnalog, gainDigital, gainMixed, sortOrder)
            VALUES (@Id, @Label, @Serial, @Product, @Enabled, @Ppm, @GainAnalog, @GainDigital, @GainMixed, @SortOrder)
            ON CONFLICT(id) DO UPDATE SET
                label = excluded.label, serial = excluded.serial, product = excluded.product,
                enabled = excluded.enabled, ppm = excluded.ppm, gainAnalog = excluded.gainAnalog,
                gainDigital = excluded.gainDigital, gainMixed = excluded.gainMixed,
                sortOrder = excluded.sortOrder", device);
    }

    /// <inheritdoc />
    public async Task<string?> GetSettingAsync(string key)
    {
        using var conn = GetConnection();
        return await conn.QueryFirstOrDefaultAsync<string>("SELECT value FROM settings WHERE key = @Key", new { Key = key });
    }

    /// <inheritdoc />
    public async Task SetSettingAsync(string key, string value)
    {
        using var conn = GetConnection();
        await conn.ExecuteAsync("INSERT OR REPLACE INTO settings (key, value) VALUES (@Key, @Value)", new { Key = key, Value = value });
    }

    /// <inheritdoc />
    public async Task<Dictionary<string, string>> GetAllSettingsAsync()
    {
        using var conn = GetConnection();
        var result = await conn.QueryAsync<(string Key, string Value)>("SELECT key, value FROM settings");
        return result.ToDictionary(x => x.Key, x => x.Value);
    }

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
    public async Task<IEnumerable<IncidentCandidate>> FindIncidentCandidatesAsync(string? service, double lat, double lon, double boxDegrees, string sinceUtc, string untilUtc, string excludeTransmissionId)
    {
        using var conn = GetConnection();
        // Longitude degrees shrink with latitude; widen the box so it still covers the radius.
        var lonBox = boxDegrees / Math.Max(0.01, Math.Cos(lat * Math.PI / 180.0));
        return await conn.QueryAsync<IncidentCandidate>(SqlLoader.GetSql("Insights/FindIncidentCandidates.sql"), new
        {
            Service = service,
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
        return result;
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
}
