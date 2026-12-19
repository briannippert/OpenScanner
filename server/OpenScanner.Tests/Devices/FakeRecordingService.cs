using System.Diagnostics;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;

namespace OpenScanner.Tests.Devices;

/// <summary>Records what the device asks of the recording service.</summary>
internal sealed class FakeRecordingService : IRecordingService
{
    private readonly object _gate = new();
    private readonly HashSet<double> _active = [];
    private readonly Stopwatch _sinceLastCall = Stopwatch.StartNew();
    private long _audioBytes, _loudBytes;
    private readonly Dictionary<double, long> _loudByFrequency = [];

    public sealed record Start(Channel Channel, int? Src, int? Tgt);

    public List<Start> Started { get; } = [];
    public List<(double Frequency, int? Src, int? Tgt)> IdUpdates { get; } = [];
    public List<(double Frequency, string? Tone)> Stopped { get; } = [];

    public double AudioSeconds { get { lock (_gate) return _audioBytes / 96000.0; } }
    public double LoudSeconds { get { lock (_gate) return _loudBytes / 96000.0; } }
    public double LoudSecondsOn(double frequency) { lock (_gate) return _loudByFrequency.GetValueOrDefault(frequency) / 96000.0; }
    public TimeSpan QuietFor { get { lock (_gate) return _sinceLastCall.Elapsed; } }

    /// <summary>The IDs a recording ended up with: from its start, or filled in late.</summary>
    public (int? Src, int? Tgt) IdsFor(Start rec)
    {
        lock (_gate)
        {
            int? src = rec.Src, tgt = rec.Tgt;
            foreach (var u in IdUpdates.Where(u => u.Frequency == rec.Channel.Frequency))
            {
                src ??= u.Src;
                tgt ??= u.Tgt;
            }
            return (src, tgt);
        }
    }

    public void StartParallelRecording(Channel channel, int? src, int? tgt, LinkedList<byte[]>? preRoll)
    {
        lock (_gate)
        {
            Started.Add(new Start(channel, src, tgt));
            _active.Add(channel.Frequency);
            foreach (var chunk in preRoll ?? []) CountAudio(channel.Frequency, chunk);
            _sinceLastCall.Restart();
        }
    }

    public void ProcessAudio(double frequency, byte[] audio)
    {
        lock (_gate)
        {
            if (_active.Contains(frequency)) CountAudio(frequency, audio);
            _sinceLastCall.Restart();
        }
    }

    public void UpdateSourceTarget(double frequency, int? src, int? tgt)
    {
        lock (_gate) { IdUpdates.Add((frequency, src, tgt)); _sinceLastCall.Restart(); }
    }

    public void StopEncryptedRecording(double frequency, string? lastDetectedTone) => StopParallelRecording(frequency, lastDetectedTone);
    public void StopParallelRecording(double frequency, string? lastDetectedTone)
    {
        lock (_gate)
        {
            if (_active.Remove(frequency)) Stopped.Add((frequency, lastDetectedTone));
            _sinceLastCall.Restart();
        }
    }

    public bool IsChannelRecording(double frequency) { lock (_gate) return _active.Contains(frequency); }
    public string? RecordingIdFor(double frequency) => IsChannelRecording(frequency) ? $"log_{frequency}" : null;

    private void CountAudio(double frequency, byte[] chunk)
    {
        _audioBytes += chunk.Length;
        if (!OffAirFixtures.IsLoud(chunk)) return;
        _loudBytes += chunk.Length;
        _loudByFrequency[frequency] = _loudByFrequency.GetValueOrDefault(frequency) + chunk.Length;
    }

    // Legacy single-recording API and speaker chain: unused by this path.
    public event Action<CallLog>? OnNewLog { add { } remove { } }
    public bool IsRecording => false;
    public string? CurrentRecordingId => null;
    public int ActiveRecordingCount { get { lock (_gate) return _active.Count; } }
    public IReadOnlyCollection<string> ActiveRecordingIds => [];
    public void StartRecording(Channel channel, int? src, int? tgt, LinkedList<byte[]> preRollBuffer) { }
    public void UpdateSourceTarget(int? src, int? tgt) { }
    public void AppendSpeaker(int src) { }
    public void AppendSpeaker(double frequency, int src) { }
    public void StopRecording(Channel channel, string? lastDetectedTone) { }
    public void ProcessAudio(byte[] audio) { }
}
