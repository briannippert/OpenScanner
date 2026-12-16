using Dapper;
using Microsoft.Data.Sqlite;
using OpenScanner.Server.Models;
using Microsoft.Extensions.Configuration;
using OpenScanner.Server.Interfaces;

namespace OpenScanner.Server;

/// <summary>
/// SQLite implementation of the database interface.
/// </summary>
public partial class Database : IDatabase
{
    private volatile string _nfmNoiseReduction;
    /// <inheritdoc />
    public string NfmNoiseReduction => _nfmNoiseReduction;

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
        Mutes = new(this);
        Mutes.Refresh();
        _nfmNoiseReduction = GetSettingAsync("NfmNoiseReduction").GetAwaiter().GetResult() ?? "off";
    }

    public Services.LiveAudioMuteService Mutes { get; }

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
        conn.Execute("CREATE TABLE IF NOT EXISTS scan_groups (id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL, avoid INTEGER NOT NULL DEFAULT 0)");
        try { conn.Execute("ALTER TABLE channels ADD COLUMN groupId INTEGER"); } catch (SqliteException ex) when (ex.SqliteErrorCode == 1 && ex.Message.Contains("duplicate column name")) { }
        try { conn.Execute("ALTER TABLE channels ADD COLUMN highPriority INTEGER NOT NULL DEFAULT 0"); } catch (SqliteException ex) when (ex.SqliteErrorCode == 1 && ex.Message.Contains("duplicate column name")) { }
        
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
        try { conn.Execute("ALTER TABLE channels ADD COLUMN receiver TEXT;"); } catch (Exception ex) { _logger.LogDebug(ex, "Migration skip: receiver column already exists or failed"); }
        try { conn.Execute("ALTER TABLE channels ADD COLUMN city TEXT;"); } catch (Exception ex) { _logger.LogDebug(ex, "Migration skip: city column already exists or failed"); }
        try { conn.Execute("ALTER TABLE channels ADD COLUMN state TEXT;"); } catch (Exception ex) { _logger.LogDebug(ex, "Migration skip: state column already exists or failed"); }
        try { conn.Execute("ALTER TABLE channels ADD COLUMN bandwidth TEXT;"); } catch (Exception ex) { _logger.LogDebug(ex, "Migration skip: bandwidth column already exists or failed"); }
        try { conn.Execute("ALTER TABLE channels ADD COLUMN p25Demodulation TEXT;"); } catch (Exception ex) { _logger.LogDebug(ex, "Migration skip: p25Demodulation column already exists or failed"); }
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

        // Preserve existing P25 history when adding DMR reports to the shared event log.
        if (conn.ExecuteScalar<int>("SELECT count(*) FROM pragma_table_info('p25_data') WHERE name='protocol'") == 0)
        {
            using var migration = conn.BeginTransaction();
            conn.Execute("""
                ALTER TABLE p25_data ADD COLUMN protocol TEXT NOT NULL DEFAULT 'P25';
                ALTER TABLE p25_data ADD COLUMN colorCode INTEGER;
                ALTER TABLE p25_data ADD COLUMN slot INTEGER;
                """, transaction: migration);
            migration.Commit();
        }
        if (conn.ExecuteScalar<int>("SELECT count(*) FROM pragma_table_info('fire_tones') WHERE name='channelFrequency'") == 0)
            conn.Execute("ALTER TABLE fire_tones ADD COLUMN channelFrequency REAL");
        if (conn.ExecuteScalar<int>("SELECT count(*) FROM pragma_table_info('channels') WHERE name='ctcssHz'") == 0)
            conn.Execute("ALTER TABLE channels ADD COLUMN ctcssHz REAL");
        if (conn.ExecuteScalar<int>("SELECT count(*) FROM pragma_table_info('channels') WHERE name='muted'") == 0)
            conn.Execute("ALTER TABLE channels ADD COLUMN muted INTEGER NOT NULL DEFAULT 0");
        conn.Execute("CREATE TABLE IF NOT EXISTS MutedScanGroups(id INTEGER PRIMARY KEY)");
        conn.Execute("CREATE TABLE IF NOT EXISTS MutedGroups(tag TEXT PRIMARY KEY)");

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
        if (key == "NfmNoiseReduction") _nfmNoiseReduction = value;
    }

    /// <inheritdoc />
    public async Task<Dictionary<string, string>> GetAllSettingsAsync()
    {
        using var conn = GetConnection();
        var result = await conn.QueryAsync<(string Key, string Value)>("SELECT key, value FROM settings");
        return result.ToDictionary(x => x.Key, x => x.Value);
    }
}
