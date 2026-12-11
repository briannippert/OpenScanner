using System.Collections.Concurrent;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;
using OpenScanner.Server.Services;
using OpenScanner.Server.Devices;

namespace OpenScanner.Server.Services.LocalStations;

/// <summary>Tests nearby FCC frequencies and saves channels on which decoded audio was heard.</summary>
public sealed class AutoConfigureService(LocalStationService stations, GpsService gps, IChannelService channels, IDatabase db, IRecordingService recording, IRadioSource radio, ILogger<AutoConfigureService> logger, SdrManager? manager = null, RadioCoordinator? coordinator = null)
{
    private string _marker = "";
    private readonly object _lock = new();
    private CancellationTokenSource? _cancel;
    private readonly ConcurrentDictionary<(double Frequency, string Mode), (Channel Channel, double Seconds)> _heard = new();
    public bool SupportsSdr => radio is not IZoneReceiver zone || zone.HasSdr;
    public bool Running { get { lock (_lock) return _cancel != null; } }
    internal TimeSpan RunDuration { get; set; } = TimeSpan.FromMinutes(30);
    internal TimeSpan QuietDwell { get; set; } = TimeSpan.FromSeconds(5);
    internal TimeSpan BatchDuration { get; set; } = TimeSpan.FromSeconds(30);
    public string Status { get; private set; } = "Idle";
    public DateTimeOffset? EndsAt { get; private set; }
    public int Heard => _heard.Count;
    public int Added { get; private set; }
    public string? Error { get; private set; }

    public bool Start(string? zip, bool useGps, string? receiverId = null)
    {
        lock (_lock)
        {
            if (_cancel != null || !SupportsSdr || (manager != null && string.IsNullOrWhiteSpace(receiverId))) return false;
            _cancel = new CancellationTokenSource();
            _heard.Clear(); _marker = $"Auto-configure {Guid.NewGuid():N}"; Added = 0; Error = null; Status = "Loading nearby frequencies"; EndsAt = null;
            _ = RunAsync(zip, useGps, receiverId, _cancel.Token);
            return true;
        }
    }
    public void Cancel() { lock (_lock) _cancel?.Cancel(); }

    private void Record(Channel channel, double duration)
    {
        if (channel.Description != _marker || duration < 0.5) return;
        var key = (Math.Round(channel.Frequency, 4), channel.Mode);
        _heard.AddOrUpdate(key, (channel, duration), (_, existing) => (existing.Channel, existing.Seconds + duration));
    }

    // Land-mobile ranges that include US public-safety allocations, including
    // shared bands and regional T-band allocations. Some licenses are non-public-safety.
    internal static bool IsPublicSafetyBand(double mhz) => mhz is
        >= 25 and < 50 or >= 150 and < 174 or >= 220 and < 222 or
        >= 421 and < 430 or >= 450 and < 512 or
        >= 769 and < 775 or >= 799 and < 805 or
        >= 806 and < 824 or >= 851 and < 869;

    internal static bool IsPublicSafetyLicense(FccArchive.Station station) =>
        station.ServiceCode is "PW" or "YW" or "GE" or "YE" or "GP" or "YP" or "GF" or "YF" or "QM" or "SG" or "SL" or "SY";

    internal static IEnumerable<string> TrialModes(IEnumerable<FccArchive.Station> stations)
    {
        var rows = stations.ToArray();
        var modes = FccArchive.SupportedModes(rows.SelectMany(s => s.Emissions), requireVoice: true);
        // Some conventional public-safety records still list analog after a move to P25.
        return modes is ["NFM"] && rows.Any(IsPublicSafetyLicense) ? ["P25", "NFM"] : modes;
    }

    internal static List<List<Channel[]>> BuildWindows(IEnumerable<Channel> candidates)
    {
        var windows = new List<List<Channel[]>>();
        // Pack from the lowest remaining frequency to cover the largest contiguous
        // set that fits. Keep the existing limit on simultaneous decoder workload.
        foreach (var group in candidates.GroupBy(c => Math.Round(c.Frequency, 4)).OrderBy(g => g.Key))
        {
            var modes = group.ToArray();
            if (windows.Count == 0 || windows[^1].Count == 25 ||
                !ScanBanks.Fits(windows[^1][0][0].Frequency, modes[0].Frequency))
                windows.Add([]);
            windows[^1].Add(modes);
        }
        return windows;
    }

    internal static bool HasSurveySignal(IReadOnlyList<SpectrumPoint> spectrum, double frequency)
    {
        var nearby = spectrum.Where(p => Math.Abs(p.Frequency - frequency) is >= 0.025 and <= 0.10)
            .Select(p => p.Db).Where(double.IsFinite).Order().ToArray();
        if (nearby.Length < 4) return false;
        var floor = nearby[nearby.Length / 2];
        return spectrum.Any(p => Math.Abs(p.Frequency - frequency) <= 0.00625 && p.Db >= floor + 8);
    }

    private async Task<List<List<Channel[]>>> SurveyAsync(
        string deviceId, List<List<Channel[]>> windows, DateTimeOffset runEnd, CancellationToken ct)
    {
        if (manager == null || coordinator == null) return windows;

        // Give the reserved worker an assignment so it exists for the survey.
        manager.SetAutoConfigureChannels(deviceId, windows[0].Select(group => group[0]).ToList());
        var active = new List<List<Channel[]>>();
        var quiet = new List<List<Channel[]>>();
        var budget = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(60);
        var latest = runEnd - TimeSpan.FromMinutes(1);
        if (latest < budget) budget = latest;
        try
        {
            foreach (var window in windows)
            {
                ct.ThrowIfCancellationRequested();
                var candidates = window.Select(group => group[0]).ToArray();
                if (DateTimeOffset.UtcNow >= budget) { quiet.Add(window); continue; }
                var center = ScanBanks.Build(candidates)[0].CenterFrequency;
                var samples = await coordinator.SurveyAutoConfigureWindowAsync(deviceId, center, ct);
                var destination = samples.Any(sample => candidates.Any(c => HasSurveySignal(sample, c.Frequency))) ? active : quiet;
                destination.Add(window);
            }
        }
        finally
        {
            // Drop the survey worker before assigning audio decoders.
            manager.SetAutoConfigureChannels(deviceId, []);
        }

        // Give activity windows an extra visit per pass. Keep every quiet window
        // eligible because brief transmissions can fall between survey samples.
        return [.. active, .. quiet, .. active];
    }

    private async Task ListenAsync(IReadOnlyList<Channel> batch, DateTimeOffset runEnd, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var deadline = now + BatchDuration;
        if (runEnd < deadline) deadline = runEnd;
        var quietUntil = now + QuietDwell;

        while (now < deadline)
        {
            // Use per-frequency recording activity so audio on another receiver
            // does not keep this window open.
            if (batch.Any(c => recording.IsChannelRecording(c.Frequency)))
                quietUntil = now + QuietDwell;
            if (now >= quietUntil) break;

            var delay = TimeSpan.FromMilliseconds(250);
            if (deadline - now < delay) delay = deadline - now;
            if (quietUntil - now < delay) delay = quietUntil - now;
            await Task.Delay(delay, ct);
            now = DateTimeOffset.UtcNow;
        }
    }

    private async Task RunAsync(string? zip, bool useGps, string? receiverId, CancellationToken ct)
    {
        bool startedRadio = false, reserved = false, startedWorker = false;
        try
        {
            (double Lat, double Lon) location;
            if (useGps)
            {
                var fix = gps.GetLastLocation();
                if (fix == null || fix.Fix < 2) throw new InvalidOperationException("A current GPS fix is required.");
                location = (fix.Lat, fix.Lon);
            }
            else location = await stations.ZipLocationAsync(zip ?? "", ct);
            var results = await stations.FindAsync(location.Lat, location.Lon, ct, radiusMiles: 10);
            var saved = (await db.GetAllChannelsAsync()).ToList();
            var candidates = results.Where(s => IsPublicSafetyBand(s.Frequency) && saved.All(c => Math.Abs(c.Frequency - s.Frequency) >= 0.00005))
                .GroupBy(s => Math.Round(s.Frequency, 4))
                .OrderByDescending(g => g.Any(IsPublicSafetyLicense))
                .Select(g => {
                    var first = g.FirstOrDefault(IsPublicSafetyLicense) ?? g.First();
                    return TrialModes(g).Select(mode =>
                        new Channel(first.Frequency, first.Licensee, _marker, mode) { Id = -(int)Math.Round(first.Frequency * 10000), License = first.CallSign, City = first.City, State = first.State });
                }).Where(group => group.Any()).Take(200).SelectMany(group => group).ToList();
            if (candidates.Count == 0) throw new InvalidOperationException("No nearby frequencies in public-safety bands with supported voice emissions were found.");
            if (manager != null)
            {
                if (!manager.ReserveForAutoConfigure(receiverId!)) throw new InvalidOperationException("The selected SDR is not available.");
                reserved = true;
            }
            recording.OnVerifiedAudio += Record;
            if (manager == null && radio.GetState().Status == "IDLE") { radio.Start(); startedRadio = true; }
            EndsAt = DateTimeOffset.UtcNow.Add(RunDuration);
            Status = "Surveying nearby frequencies for signal activity";
            var windows = await SurveyAsync(receiverId!, BuildWindows(candidates), EndsAt.Value, ct);
            Status = "Scanning nearby frequencies";
            int windowIndex = 0, cycle = 0;
            while (DateTimeOffset.UtcNow < EndsAt.Value)
            {
                ct.ThrowIfCancellationRequested();
                // One mode per frequency in each batch, avoiding duplicate tuning of a frequency.
                var batch = windows[windowIndex].Select(modes => modes[cycle % modes.Length]).ToList();
                if (manager != null)
                {
                    manager.SetAutoConfigureChannels(receiverId!, batch);
                    if (!startedWorker && coordinator != null) startedWorker = coordinator.StartAutoConfigureReceiver(receiverId!);
                }
                else channels.SetTemporaryChannels(batch);
                if (++windowIndex == windows.Count) { windowIndex = 0; cycle++; }
                await ListenAsync(batch, EndsAt.Value, ct);
                // End any candidate still held by continuous carrier before advancing. The
                // short lockout lets the hopping receiver leave even if the next batch is identical.
                foreach (var candidate in batch.Where(c => recording.IsChannelRecording(c.Frequency)))
                {
                    recording.StopParallelRecording(candidate.Frequency, null);
                    radio.AvoidFrequency(candidate.Frequency, 2);
                }
            }
            Status = "Finishing recordings";
            if (manager != null) manager.SetAutoConfigureChannels(receiverId!, []);
            else channels.SetTemporaryChannels([]);
            await recording.WhenFinalized().WaitAsync(ct);
            Status = "Saving heard channels";
            foreach (var winner in _heard.Values.GroupBy(x => Math.Round(x.Channel.Frequency, 4)).Select(g => g.OrderByDescending(x => x.Channel.Mode is "P25" or "DMR")
                .ThenByDescending(x => x.Seconds).First()))
            {
                ct.ThrowIfCancellationRequested();
                var current = await db.GetAllChannelsAsync();
                if (current.Any(c => Math.Abs(c.Frequency - winner.Channel.Frequency) < 0.00005)) continue;
                var channel = winner.Channel;
                channel.Id = null; channel.Description = "";
                await db.AddChannelAsync(channel); Added++;
            }
            Status = $"Complete: added {Added} channels";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { Status = "Cancelled"; }
        catch (Exception e) { logger.LogWarning(e, "Auto-configuration failed"); Error = e.Message; Status = "Failed"; }
        finally
        {
            recording.OnVerifiedAudio -= Record;
            if (Added > 0) channels.ReloadChannels();
            if (startedWorker) coordinator!.StopAutoConfigureReceiver(receiverId!);
            if (reserved) manager!.ReleaseAutoConfigure(receiverId!);
            else if (manager == null) channels.SetTemporaryChannels([]);
            if (startedRadio) radio.Stop();
            lock (_lock) { _cancel?.Dispose(); _cancel = null; }
        }
    }
}
