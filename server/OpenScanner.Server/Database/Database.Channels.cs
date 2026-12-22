using Dapper;
using Microsoft.Data.Sqlite;
using OpenScanner.Server.Models;
using Microsoft.Extensions.Configuration;
using OpenScanner.Server.Interfaces;

namespace OpenScanner.Server;

// Channels and the dongles that receive them, aliases, 10-codes, and fire tones.
public partial class Database
{
    /// <inheritdoc />
    public async Task<IEnumerable<Channel>> GetAllChannelsAsync()
    {
        using var conn = GetConnection();
        var channels = await conn.QueryAsync<Channel>(SqlLoader.GetSql("Channels/GetAll.sql"));
        foreach (var c in channels) c.EffectiveMuted = Mutes.IsMuted(c);
        return channels;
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
        var id = await conn.ExecuteScalarAsync<int>(SqlLoader.GetSql("Channels/Insert.sql"), channel);
        Mutes.Refresh();
        return id;
    }

    /// <inheritdoc />
    public async Task UpdateChannelAsync(Channel channel)
    {
        using var conn = GetConnection();
        await conn.ExecuteAsync(SqlLoader.GetSql("Channels/Update.sql"), channel);
        Mutes.Refresh();
    }

    /// <inheritdoc />
    public async Task DeleteChannelAsync(int id)
    {
        using var conn = GetConnection();
        await conn.ExecuteAsync(SqlLoader.GetSql("Channels/Delete.sql"), new { Id = id });
        Mutes.Refresh();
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
    public async Task<IEnumerable<TenCodeOverride>> GetTenCodeOverridesAsync()
    {
        using var conn = GetConnection();
        return await conn.QueryAsync<TenCodeOverride>(SqlLoader.GetSql("TenCodes/GetAll.sql"));
    }

    /// <inheritdoc />
    public async Task SaveTenCodeOverrideAsync(TenCodeOverride entry)
    {
        using var conn = GetConnection();
        await conn.ExecuteAsync(SqlLoader.GetSql("TenCodes/Save.sql"), entry);
    }

    /// <inheritdoc />
    public async Task DeleteTenCodeOverrideAsync(string state, string code)
    {
        using var conn = GetConnection();
        await conn.ExecuteAsync(SqlLoader.GetSql("TenCodes/Delete.sql"), new { State = state, Code = code });
    }

    /// <inheritdoc />
    public async Task<IEnumerable<AliasCandidate>> GetAliasCandidatesAsync(int days)
    {
        using var conn = GetConnection();
        var since = DateTime.UtcNow.AddDays(-Math.Max(1, days)).ToString("o");
        return await conn.QueryAsync<AliasCandidate>(SqlLoader.GetSql("Aliases/Candidates.sql"), new { Since = since });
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
        return await conn.ExecuteScalarAsync<int>("INSERT INTO fire_tones (name, frequencyA, frequencyB, description, channelFrequency) VALUES (@Name, @FrequencyA, @FrequencyB, @Description, @ChannelFrequency); SELECT last_insert_rowid();", tone);
    }

    /// <inheritdoc />
    public async Task UpdateFireToneAsync(FireToneSet tone)
    {
        using var conn = GetConnection();
        await conn.ExecuteAsync("UPDATE fire_tones SET name=@Name, frequencyA=@FrequencyA, frequencyB=@FrequencyB, description=@Description, channelFrequency=@ChannelFrequency WHERE id=@Id", tone);
    }

    /// <inheritdoc />
    public async Task DeleteFireToneAsync(int id)
    {
        using var conn = GetConnection();
        await conn.ExecuteAsync("DELETE FROM fire_tones WHERE id=@Id", new { Id = id });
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
    public async Task<bool> ForgetSdrDeviceAsync(string id)
    {
        using var conn = GetConnection();
        using var transaction = conn.BeginTransaction();
        var removed = await conn.ExecuteAsync("DELETE FROM sdr_devices WHERE id = @Id", new { Id = id }, transaction);
        if (removed == 0) return false;
        await conn.ExecuteAsync("UPDATE channels SET sdrDeviceId = NULL WHERE sdrDeviceId = @Id", new { Id = id }, transaction);
        transaction.Commit();
        return true;
    }
}
