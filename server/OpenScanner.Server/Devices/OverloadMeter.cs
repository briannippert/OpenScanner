namespace OpenScanner.Server.Devices;

/// <summary>
/// Measures how often the tuner drives its 8-bit converter to the end of its range. Clipped
/// samples mean the gain is too high for a signal the antenna picks up, and they spoil every
/// channel in the capture, not only the strong one.
/// </summary>
/// <remarks>
/// Reports the worst tenth of a second in the last few minutes. An overload often lasts only as
/// long as one nearby transmission, so an average, or the present moment, would hide it.
/// Written by one capture loop at a time; <see cref="ClippedPercent"/> may be read from any thread.
/// </remarks>
internal sealed class OverloadMeter
{
    /// <summary>How long a reading counts.</summary>
    internal static readonly TimeSpan Window = TimeSpan.FromMinutes(5);

    private const int BlocksPerSecond = 10;
    // One peak per bucket, so five minutes takes 30 entries rather than 3000.
    private const long BucketMs = 10_000;

    private readonly List<(long Bucket, double Percent)> _peaks = new();
    private readonly object _lock = new();
    private long _bytes, _clipped;

    /// <summary>The worst share of clipped samples in the window, or null before the first reading.</summary>
    public double? ClippedPercent { get { lock (_lock) return _peaks.Count == 0 ? null : _peaks.Max(p => p.Percent); } }

    /// <summary>Adds raw unsigned 8-bit I/Q bytes, captured at <paramref name="sampleRate"/>.</summary>
    public void Observe(ReadOnlySpan<byte> iq, int sampleRate, long nowMs)
    {
        _bytes += iq.Length;
        _clipped += iq.Count((byte)0) + iq.Count((byte)255);
        if (_bytes < sampleRate * 2L / BlocksPerSecond) return;

        double percent = Math.Round(100.0 * _clipped / _bytes, 1);
        _bytes = _clipped = 0;
        long bucket = nowMs / BucketMs;
        lock (_lock)
        {
            if (_peaks.Count > 0 && _peaks[^1].Bucket == bucket)
                _peaks[^1] = (bucket, Math.Max(percent, _peaks[^1].Percent));
            else
                _peaks.Add((bucket, percent));
            _peaks.RemoveAll(p => p.Bucket <= bucket - (long)Window.TotalMilliseconds / BucketMs);
        }
    }
}
