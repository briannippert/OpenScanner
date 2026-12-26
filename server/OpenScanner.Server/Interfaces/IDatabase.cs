using OpenScanner.Server.Models;
using Microsoft.Data.Sqlite;

namespace OpenScanner.Server.Interfaces;

/// <summary>
/// Interface for database operations.
/// </summary>
public interface IDatabase
{
    /// <summary>
    /// Gets a new SQLite connection.
    /// </summary>
    /// <returns>A configured <see cref="SqliteConnection"/>.</returns>
    SqliteConnection GetConnection();
    Services.LiveAudioMuteService Mutes { get; }

    /// <summary>
    /// Retrieves all configured channels.
    /// </summary>
    /// <returns>A collection of channels.</returns>
    Task<IEnumerable<Channel>> GetAllChannelsAsync();

    /// <summary>The channel on <paramref name="frequency"/> (MHz), or null when none is configured.</summary>
    Task<Channel?> GetChannelByFrequencyAsync(double frequency);

    /// <summary>
    /// Retrieves channels near a specific geographic location.
    /// </summary>
    /// <param name="lat">Latitude.</param>
    /// <param name="lon">Longitude.</param>
    /// <returns>A collection of nearby channels.</returns>
    Task<IEnumerable<Channel>> GetChannelsNearAsync(double lat, double lon);

    /// <summary>
    /// Adds a new channel to the database.
    /// </summary>
    /// <param name="channel">The channel to add.</param>
    /// <returns>The ID of the newly created channel.</returns>
    Task<int> AddChannelAsync(Channel channel);

    /// <summary>
    /// Updates an existing channel.
    /// </summary>
    /// <param name="channel">The channel with updated values.</param>
    Task UpdateChannelAsync(Channel channel);

    /// <summary>
    /// Deletes a channel by ID.
    /// </summary>
    /// <param name="id">The ID of the channel to delete.</param>
    Task DeleteChannelAsync(int id);

    /// <summary>
    /// Saves a transmission log entry.
    /// </summary>
    /// <param name="log">The transmission log.</param>
    Task SaveTransmissionAsync(CallLog log);

    /// <summary>
    /// Updates only the transcription field of a transmission log entry.
    /// </summary>
    /// <param name="id">The transmission ID.</param>
    /// <param name="transcription">The transcription text.</param>
    Task UpdateTranscriptionAsync(string id, string? transcription);

    /// <summary>
    /// Retrieves the most recent transmission logs.
    /// </summary>
    /// <param name="limit">Maximum number of logs to return.</param>
    /// <returns>A collection of call logs.</returns>
    Task<IEnumerable<CallLog>> GetHistoryAsync(int limit = 100);

    /// <summary>
    /// Retrieves a single transmission log by its ID.
    /// </summary>
    /// <param name="id">The transmission ID.</param>
    /// <returns>The matching call log, or null if not found.</returns>
    Task<CallLog?> GetTransmissionByIdAsync(string id);

    /// <summary>
    /// Retrieves the IDs of the oldest non-favorite transmissions, oldest first.
    /// Used by low-disk cleanup to purge recordings while preserving favorites.
    /// </summary>
    /// <param name="limit">Maximum number of IDs to return.</param>
    /// <returns>A collection of transmission IDs, oldest first.</returns>
    Task<IEnumerable<string>> GetOldestTransmissionIdsAsync(int limit);

    /// <summary>
    /// Gets all years that have transmission data.
    /// </summary>
    /// <returns>A collection of years as strings.</returns>
    Task<IEnumerable<string>> GetTransmissionYearsAsync();

    /// <summary>
    /// Gets all months that have transmission data for a given year.
    /// </summary>
    /// <param name="year">The year.</param>
    /// <returns>A collection of months as strings.</returns>
    Task<IEnumerable<string>> GetTransmissionMonthsAsync(string year);

    /// <summary>
    /// Gets all days that have transmission data for a given year and month.
    /// </summary>
    /// <param name="year">The year.</param>
    /// <param name="month">The month.</param>
    /// <returns>A collection of days as strings.</returns>
    Task<IEnumerable<string>> GetTransmissionDaysAsync(string year, string month);

    /// <summary>
    /// Gets active channels and counts for a specific day.
    /// </summary>
    /// <param name="year">The year.</param>
    /// <param name="month">The month.</param>
    /// <param name="day">The day.</param>
    /// <returns>A collection of channel stats.</returns>
    Task<IEnumerable<dynamic>> GetTransmissionChannelsAsync(string year, string month, string day);

    /// <summary>
    /// Retrieves transmissions matching specific criteria.
    /// </summary>
    /// <param name="year">Year.</param>
    /// <param name="month">Month.</param>
    /// <param name="day">Day.</param>
    /// <param name="alphaTag">Channel Alpha Tag.</param>
    /// <param name="frequency">Frequency in MHz.</param>
    /// <returns>A collection of matching call logs.</returns>
    Task<IEnumerable<CallLog>> GetTransmissionsAsync(string year, string month, string day, string alphaTag, double frequency);

    /// <summary>
    /// Searches transmissions for a text query.
    /// </summary>
    /// <param name="query">The text to search for.</param>
    /// <returns>A collection of matching call logs.</returns>
    Task<IEnumerable<CallLog>> SearchTransmissionsAsync(string query);

    /// <summary>
    /// One page of transmissions matching <paramref name="query"/>, newest first, with
    /// incident insights attached. <see cref="TransmissionPage.NextCursor"/> is set when
    /// older matching rows remain.
    /// </summary>
    /// <param name="query">Filters and paging position.</param>
    Task<TransmissionPage> QueryTransmissionsAsync(TransmissionQuery query);

    /// <summary>
    /// Retrieves all favorited transmission logs.
    /// </summary>
    /// <returns>A collection of favorited call logs.</returns>
    Task<IEnumerable<CallLog>> GetFavoritesAsync();

    /// <summary>
    /// Sets or clears the favorite flag on a transmission.
    /// </summary>
    /// <param name="id">The transmission ID.</param>
    /// <param name="isFavorite">True to favorite, false to unfavorite.</param>
    Task SetFavoriteAsync(string id, bool isFavorite);

    /// <summary>
    /// Deletes a specific transmission log.
    /// </summary>
    /// <param name="id">The ID of the transmission.</param>
    Task DeleteTransmissionAsync(string id);

    /// <summary>
    /// Clears all transmission history.
    /// </summary>
    Task ClearHistoryAsync();

    /// <summary>
    /// Gets aggregate recording/transcription statistics for diagnostics:
    /// total recordings, how many are transcribed, and the oldest/newest timestamps.
    /// </summary>
    Task<DbStats> GetDbStatsAsync();

    /// <summary>
    /// Checks the database and counts the rows in each table, without reading what they hold.
    /// </summary>
    Task<DbSummary> GetDbSummaryAsync();

    /// <summary>
    /// Gets recordings with a missing (null/empty) transcription whose timestamp is
    /// at or after <paramref name="sinceUtc"/>. Used by the transcription backfill job.
    /// </summary>
    Task<IEnumerable<CallLog>> GetUntranscribedSinceAsync(DateTime sinceUtc);

    /// <summary>
    /// Streams transmissions for the export downloads, oldest first: only those with
    /// a transcription, or every one when <paramref name="includeUntranscribed"/> is set.
    /// </summary>
    IAsyncEnumerable<CallLog> StreamExportRowsAsync(bool includeUntranscribed, CancellationToken ct = default);

    /// <summary>
    /// Counts transmissions per UTC hour since <paramref name="sinceUtc"/>, oldest
    /// first. Hours with no transmissions are omitted.
    /// </summary>
    Task<IEnumerable<ActivityBucket>> GetTransmissionHourlyCountsAsync(DateTime sinceUtc);

    /// <summary>
    /// Aggregates transmissions in [<paramref name="sinceUtc"/>, <paramref name="untilUtc"/>):
    /// headline totals plus the <paramref name="top"/> busiest channels, talkgroups, source
    /// radios and fire tone sets. With <paramref name="detail"/> it also fills the previous
    /// window's totals, the hourly series, per-channel series, length buckets, services and
    /// call types (the statistics page wants them; the dashboard, polling, does not).
    /// <see cref="TransmissionStats.Days"/>, From and To are left for the caller.
    /// </summary>
    Task<TransmissionStats> GetTransmissionStatsAsync(DateTime sinceUtc, DateTime untilUtc, int top, bool detail = false);

    // Fire Tones
    
    /// <summary>
    /// Retrieves all fire tone sets.
    /// </summary>
    /// <returns>A collection of fire tone sets.</returns>
    Task<IEnumerable<FireToneSet>> GetAllFireTonesAsync();

    /// <summary>
    /// Adds a new fire tone set.
    /// </summary>
    /// <param name="tone">The tone set to add.</param>
    /// <returns>The ID of the new tone set.</returns>
    Task<int> AddFireToneAsync(FireToneSet tone);

    /// <summary>
    /// Updates an existing fire tone set.
    /// </summary>
    /// <param name="tone">The updated tone set.</param>
    Task UpdateFireToneAsync(FireToneSet tone);

    /// <summary>
    /// Deletes a fire tone set.
    /// </summary>
    /// <param name="id">The ID of the tone set to delete.</param>
    Task DeleteFireToneAsync(int id);

    // Radio Aliases (per-channel display names for SRC / TG)

    /// <summary>Retrieves all radio aliases.</summary>
    Task<IEnumerable<RadioAlias>> GetAliasesAsync();

    /// <summary>Adds (or updates on conflict) a radio alias; returns its row id.</summary>
    Task<int> AddAliasAsync(RadioAlias alias);

    /// <summary>Updates an existing radio alias by id.</summary>
    Task UpdateAliasAsync(RadioAlias alias);

    /// <summary>Deletes a radio alias by id.</summary>
    Task DeleteAliasAsync(int id);

    /// <summary>
    /// Imports aliases additively: inserts only those whose (kind, value, channel) is
    /// not already named, never overwriting existing names. Returns the number added.
    /// </summary>
    Task<int> ImportAliasesAsync(IEnumerable<RadioAlias> aliases);

    /// <summary>
    /// Returns the distinct SRC and TG values seen on each channel within the last
    /// <paramref name="days"/> days, with occurrence counts and last-seen timestamps.
    /// </summary>
    Task<IEnumerable<AliasCandidate>> GetAliasCandidatesAsync(int days);

    // 10-codes (the user's changes to the lists that ship with the client)

    /// <summary>Retrieves every changed, added or hidden 10-code.</summary>
    Task<IEnumerable<TenCodeOverride>> GetTenCodeOverridesAsync();

    /// <summary>Adds or replaces the change for one state's code.</summary>
    Task SaveTenCodeOverrideAsync(TenCodeOverride entry);

    /// <summary>Removes the change for one state's code, so the shipped meaning applies again.</summary>
    Task DeleteTenCodeOverrideAsync(string state, string code);

    // Radio Events (fire tone-out and MDC1200 detections)

    /// <summary>
    /// Persists a decoded signaling event (fire tone-out or MDC1200 packet).
    /// </summary>
    /// <param name="e">The event to store.</param>
    Task AddRadioEventAsync(RadioEvent e);

    /// <summary>
    /// Retrieves the most recent radio events, newest first.
    /// </summary>
    /// <param name="limit">Maximum number of events to return.</param>
    Task<IEnumerable<RadioEvent>> GetRadioEventsAsync(int limit = 100);

    /// <summary>
    /// Clears all stored radio events.
    /// </summary>
    Task ClearRadioEventsAsync();

    // Settings

    /// <summary>
    /// Pins channels to an SDR for Manual assignment mode, or unpins them with null.
    /// Kept separate from <see cref="UpdateChannelAsync"/> so that editing a channel from a
    /// client that doesn't know about SDR assignment can't silently clear it.
    /// </summary>
    Task SetChannelSdrDeviceAsync(IEnumerable<int> channelIds, string? deviceId);

    /// <summary>Retrieves every SDR dongle OpenScanner has seen, in display order.</summary>
    Task<IEnumerable<SdrDeviceConfig>> GetSdrDevicesAsync();

    /// <summary>Inserts or updates the stored settings for one SDR dongle.</summary>
    Task UpsertSdrDeviceAsync(SdrDeviceConfig device);

    /// <summary>Forgets an SDR and clears channel pins to it in one transaction. Returns false if unknown.</summary>
    Task<bool> ForgetSdrDeviceAsync(string id);

    /// <summary>Cached for use on the SDR audio thread.</summary>
    string NfmNoiseReduction => "off";

    /// <summary>
    /// Retrieves a system setting by key.
    /// </summary>
    /// <param name="key">The setting key.</param>
    /// <returns>The setting value, or null if not found.</returns>
    Task<string?> GetSettingAsync(string key);

    /// <summary>
    /// Sets a system setting value.
    /// </summary>
    /// <param name="key">The setting key.</param>
    /// <param name="value">The value to set.</param>
    Task SetSettingAsync(string key, string value);

    /// <summary>
    /// Retrieves all system settings.
    /// </summary>
    /// <returns>A dictionary of all settings.</returns>
    Task<Dictionary<string, string>> GetAllSettingsAsync();

    // AI call analysis

    /// <summary>Inserts or replaces the AI analysis of a transmission.</summary>
    Task SaveInsightAsync(TransmissionInsight insight);

    /// <summary>Gets the AI analysis of a transmission, or null if it has none.</summary>
    Task<TransmissionInsight?> GetInsightAsync(string transmissionId);

    /// <summary>Geolocated incidents matching <paramref name="filter"/>, newest first.</summary>
    Task<IEnumerable<MapCall>> GetMapCallsAsync(MapCallFilter filter);

    /// <summary>
    /// Transcribed transmissions that have not been analyzed yet, newest first; only those at or
    /// after <paramref name="sinceUtc"/> (round-trip UTC) when it is set.
    /// </summary>
    Task<IEnumerable<CallLog>> GetUnanalyzedAsync(int limit, string? sinceUtc = null);

    /// <summary>Number of transcribed transmissions not analyzed yet, optionally since <paramref name="sinceUtc"/>.</summary>
    Task<int> CountUnanalyzedAsync(string? sinceUtc = null);

    /// <summary>
    /// Calls that may be the same incident as a new call: grouped ones inside a box of
    /// <paramref name="boxDegrees"/> around the point (none when it is null), and any with an
    /// address, of every service and channel, with a transmission timestamp
    /// between <paramref name="sinceUtc"/> and <paramref name="untilUtc"/> (round-trip UTC),
    /// excluding <paramref name="excludeTransmissionId"/>. A call in no incident yet is returned
    /// with its own id as the incident it would start.
    /// </summary>
    Task<IEnumerable<IncidentCandidate>> FindIncidentCandidatesAsync(double? lat, double? lon, double boxDegrees, string sinceUtc, string untilUtc, string excludeTransmissionId);

    /// <summary>
    /// Up to <paramref name="limit"/> transcribed calls on one channel (same alpha tag, frequency
    /// within 0.0005 MHz) with a timestamp in [<paramref name="sinceUtc"/>, <paramref name="untilUtc"/>)
    /// (round-trip UTC), excluding <paramref name="excludeTransmissionId"/>, newest first, with
    /// any stored call type and summary.
    /// </summary>
    Task<IEnumerable<ChannelHistoryCall>> GetChannelHistoryAsync(string alphaTag, double frequency, string sinceUtc, string untilUtc, string excludeTransmissionId, int limit);

    /// <summary>
    /// Each geocoder-matched address on one channel (same alpha tag, frequency within 0.0005 MHz)
    /// at or after <paramref name="sinceUtc"/> (round-trip UTC), with how many calls matched it.
    /// </summary>
    Task<IEnumerable<AddressCount>> GetChannelStreetsAsync(string alphaTag, double frequency, string sinceUtc);

    /// <summary>
    /// Up to <paramref name="limit"/> transcribed calls of one incident, newest first, with their
    /// stored analysis: its first two calls and the most recent ones.
    /// </summary>
    Task<IEnumerable<IncidentCallRow>> GetIncidentCallsAsync(string incidentId, int limit);

    /// <summary>The latest status of each unit heard on a channel between the two times.</summary>
    Task<IReadOnlyList<UnitStatusRow>> GetUnitBoardAsync(string alphaTag, double frequency, string sinceUtc, string untilUtc);

    /// <summary>The latest status of each unit on the given incidents, up to <paramref name="untilUtc"/> or now.</summary>
    Task<IReadOnlyList<UnitStatusRow>> GetIncidentUnitsAsync(IEnumerable<string> incidentIds, string? untilUtc = null);

    /// <summary>Replaces what one call said about units.</summary>
    Task SaveUnitStatusesAsync(string transmissionId, IReadOnlyList<UnitStatusRow> rows);

    /// <summary>Inserts or replaces the AI summary of an incident.</summary>
    Task SaveIncidentSummaryAsync(IncidentSummary summary);

    /// <summary>The stored summaries of the given incidents, keyed by incident id; ids without one are absent.</summary>
    Task<IReadOnlyDictionary<string, IncidentSummary>> GetIncidentSummariesAsync(IEnumerable<string> incidentIds);

    /// <summary>
    /// Incident calls without an incident id that have a location or are linked to an earlier
    /// incident call, oldest first.
    /// </summary>
    Task<IEnumerable<UngroupedIncident>> GetUngroupedIncidentsAsync();

    /// <summary>Sets the incident group of one analyzed transmission.</summary>
    Task SetIncidentIdAsync(string transmissionId, string incidentId);

    /// <summary>Moves one analyzed transmission, and what it said about units, to another incident.</summary>
    Task MoveToIncidentAsync(string transmissionId, string incidentId);
}
