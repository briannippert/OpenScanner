using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;

namespace OpenScanner.Server.Services;

public class ChannelService : IChannelService
{
    private readonly IDatabase _db;
    private readonly ILogger<ChannelService> _logger;
    private (double Lat, double Lon)? _lastGeoPosition;
    private IReadOnlyList<Channel> _temporary = Array.Empty<Channel>();
    private bool _temporaryEnabled;

    public void SetTemporaryChannels(IReadOnlyList<Channel> channels)
    {
        _temporary = channels;
        _temporaryEnabled = channels.Count > 0;
        ReloadChannels();
    }

    public List<Channel> Channels { get; private set; } = new();

    /// <inheritdoc />
    public event Action? ChannelsChanged;

    public ChannelService(IDatabase db, ILogger<ChannelService> logger)
    {
        _db = db;
        _logger = logger;
        ReloadChannels();
    }

    public void ReloadChannels()
    {
        Task.Run(async () => {
            var saved = (await _db.GetAllChannelsAsync()).ToList();
            var extra = _temporaryEnabled ? _temporary.Where(c => saved.All(s => Math.Abs(s.Frequency - c.Frequency) >= 0.00005)) : [];
            Channels = saved.Concat(extra).ToList();
            _logger.LogInformation($"Loaded {Channels.Count} channels.");
            ChannelsChanged?.Invoke();
        });
    }

    public void CheckGeoRefresh(double lat, double lon)
    {
        if (_temporaryEnabled) return;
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

    private void RefreshGeoChannels(double lat, double lon)
    {
        Task.Run(async () => {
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
}
