using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;

namespace OpenScanner.Server.Services;

public class ChannelService : IChannelService
{
    private readonly IDatabase _db;
    private readonly ILogger<ChannelService> _logger;
    private (double Lat, double Lon)? _lastGeoPosition;

    // Reloads run one at a time. Fire-and-forget reloads could finish out of order, so an
    // older channel list overwrote a newer one, and their exceptions were never logged.
    private readonly SemaphoreSlim _reloadGate = new(1, 1);

    public List<Channel> Channels { get; private set; } = new();

    /// <inheritdoc />
    public event Action? ChannelsChanged;

    public ChannelService(IDatabase db, ILogger<ChannelService> logger)
    {
        _db = db;
        _logger = logger;
        ReloadChannels();
    }

    public void ReloadChannels() => RunReload("reload channels", async () =>
    {
        Channels = (await _db.GetAllChannelsAsync()).ToList();
        _logger.LogInformation($"Loaded {Channels.Count} channels.");
        ChannelsChanged?.Invoke();
    });

    /// <summary>Runs a reload in the background, after any reload already running, and logs failures.</summary>
    private void RunReload(string what, Func<Task> reload) => Task.Run(async () =>
    {
        await _reloadGate.WaitAsync();
        try { await reload(); }
        catch (Exception ex) { _logger.LogError(ex, "Failed to {What}", what); }
        finally { _reloadGate.Release(); }
    });

    public void CheckGeoRefresh(double lat, double lon)
    {
        if (!_lastGeoPosition.HasValue)
        {
            _lastGeoPosition = (lat, lon);
            RefreshGeoChannels(lat, lon);
            return;
        }

        // Only refresh if moved > 1 mile
        double dist = CalculateDistance(_lastGeoPosition.Value.Lat, _lastGeoPosition.Value.Lon, lat, lon);
        if (dist > 1.0)
        {
            _lastGeoPosition = (lat, lon);
            RefreshGeoChannels(lat, lon);
        }
    }

    private void RefreshGeoChannels(double lat, double lon) => RunReload("refresh nearby channels", async () =>
    {
        var localChannels = (await _db.GetChannelsNearAsync(lat, lon)).ToList();
        if (localChannels.Count > 0)
        {
            _logger.LogInformation($"Geo-Sync: Found {localChannels.Count} local channels.");
            // A DM-1701 scans its whole zone wherever it is, and needs its channels' avoids.
            var radio = (await _db.GetAllChannelsAsync()).Where(c => c.IsOnRadio && localChannels.All(l => l.Id != c.Id));
            Channels = localChannels.Concat(radio).ToList();
            ChannelsChanged?.Invoke();
        }
    });

    private double CalculateDistance(double lat1, double lon1, double lat2, double lon2)
    {
        var d1 = lat1 * (Math.PI / 180.0);
        var num1 = lon1 * (Math.PI / 180.0);
        var d2 = lat2 * (Math.PI / 180.0);
        var num2 = lon2 * (Math.PI / 180.0) - num1;
        var d3 = Math.Pow(Math.Sin((d2 - d1) / 2.0), 2.0) + Math.Cos(d1) * Math.Cos(d2) * Math.Pow(Math.Sin(num2 / 2.0), 2.0);
        return 6376500.0 * (2.0 * Math.Atan2(Math.Sqrt(d3), Math.Sqrt(1.0 - d3))) * 0.000621371;
    }
}
