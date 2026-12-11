using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;

namespace OpenScanner.Server.Services.LocalStations;

/// <summary>Maintains an opt-in, temporary SDR scan list from the current GPS position.</summary>
public sealed class GpsStationService(LocalStationService stations, GpsService gps, IChannelService channels, IDatabase db, AutoConfigureService autoConfigure, IRadioSource radio, ILogger<GpsStationService> logger) : BackgroundService
{
    public string Status { get; private set; } = "Starting";
    public int Count { get; private set; }
    public IReadOnlyList<Channel> TemporaryChannels { get; private set; } = [];
    public string? Error { get; private set; }
    public bool RadioZone => radio is IGpsZoneReceiver && !autoConfigure.SupportsSdr;
    public long Revision { get; private set; }
    private (double Lat, double Lon)? _lastPosition;
    private bool _hadTemporary;
    private bool _radioFault;
    private int _lastLimit;
    private DateTimeOffset _lastRefresh = DateTimeOffset.MinValue;
    private static string RadioName(string name)
    {
        var safe = new string(name.Trim().Select(c => c is >= ' ' and <= '~' ? c : ' ').ToArray()).Trim();
        return safe.Length == 0 ? "GPS channel" : safe[..Math.Min(16, safe.Length)].TrimEnd();
    }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!autoConfigure.SupportsSdr && !RadioZone)
                {
                    if (_hadTemporary) channels.SetTemporaryChannels([]);
                    _hadTemporary = false; _lastPosition = null; Count = 0; TemporaryChannels = [];
                    Status = "GPS discovery for the DM-1701 is not yet available";
                    await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); continue;
                }
                if (autoConfigure.Running) { if (_hadTemporary) channels.SetTemporaryChannels([]); _hadTemporary = false; _lastPosition = null; Count = 0; TemporaryChannels = []; Status = "Paused during auto-configuration"; await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken); continue; }
                bool enabled = await db.GetSettingAsync("GpsLocalStations") == "true";
                var fix = gps.GetLastLocation();
                if (!enabled)
                {
                    _radioFault = false;
                    if (RadioZone && radio is IGpsZoneReceiver zoneReceiver)
                        await zoneReceiver.RestoreGpsZoneAsync();
                }
                if (RadioZone && !radio.GetState().IsHardwareConnected)
                {
                    _radioFault = false;
                    _lastPosition = null;
                    Count = 0;
                    Error = null;
                    Status = enabled ? "Waiting for DM-1701 connection" : "Disabled";
                    await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
                    continue;
                }
                if (enabled && _radioFault) { await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); continue; }
                var limit = int.TryParse(await db.GetSettingAsync("GpsLocalStationLimit"), out var configured) ? Math.Clamp(configured, 1, 500) : 10;
                if (!enabled || fix == null || fix.Fix < 2)
                {
                    if (_hadTemporary) channels.SetTemporaryChannels([]);
                    _hadTemporary = false; _lastPosition = null; Count = 0; TemporaryChannels = []; Error = null; Status = enabled ? "Waiting for GPS fix" : "Disabled";
                }
                else if (_lastLimit != limit || _lastPosition == null || DateTimeOffset.UtcNow - _lastRefresh >= TimeSpan.FromMinutes(1))
                {
                    Status = "Loading FCC data and searching nearby frequencies"; Error = null;
                    var nearby = await stations.FindAsync(fix.Lat, fix.Lon, stoppingToken);
                    if (autoConfigure.Running || await db.GetSettingAsync("GpsLocalStations") != "true" || gps.GetLastLocation() is not { Fix: >= 2 }) continue;
                    if (RadioZone && radio is IGpsZoneReceiver zone)
                    {
                        var wanted = nearby.Where(s => s.Mode != null && (s.Frequency is >= 136 and <= 174 or >= 400 and <= 480))
                            .DistinctBy(s => Math.Round(s.Frequency, 4)).Take(limit)
                            .Select(s => new Channel(s.Frequency, RadioName(s.Licensee), "", s.Mode!) { License = s.CallSign, City = s.City, State = s.State }).ToList();
                        if (wanted.Count == 0) throw new InvalidOperationException("No compatible nearby radio frequencies were found.");
                        var result = await zone.UpdateGpsZoneAsync(wanted);
                        Count = result.Count; TemporaryChannels = []; _lastPosition = (fix.Lat, fix.Lon); _lastLimit = limit; _lastRefresh = DateTimeOffset.UtcNow;
                        Status = $"Scanning GPS zone ({result.Count}/{result.Capacity} channels)"; Error = null; Revision++;
                        await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); continue;
                    }
                    var saved = (await db.GetAllChannelsAsync()).ToList();
                    var temporary = nearby.Where(s => s.Mode != null && saved.All(c => Math.Abs(c.Frequency - s.Frequency) >= 0.00005))
                        .DistinctBy(s => Math.Round(s.Frequency, 4)).Take(limit)
                        .Select(s => new Channel(s.Frequency, s.Licensee, "Nearby FCC license (temporary)", s.Mode!)
                        { Id = -(int)Math.Round(s.Frequency * 10000), License = s.CallSign, City = s.City, State = s.State }).ToList();
                    channels.SetTemporaryChannels(temporary); TemporaryChannels = temporary;
                    _hadTemporary = temporary.Count > 0; _lastPosition = (fix.Lat, fix.Lon); _lastLimit = limit; _lastRefresh = DateTimeOffset.UtcNow; Count = temporary.Count; Status = temporary.Count > 0 ? "Scanning nearby frequencies" : "No nearby frequencies with an unambiguous supported mode";
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                if (RadioZone) { _radioFault = ex is IOException && ex.Message.Contains("rollback was incomplete", StringComparison.Ordinal); Error = $"{ex.Message} {(_radioFault ? "Turn GPS discovery off and on to retry." : "Retrying.")}"; }
                else Error = "Unable to load FCC station data. Retrying.";
                Status = "Lookup failed"; logger.LogWarning(ex, "GPS station lookup failed");
            }
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        }
    }
}
