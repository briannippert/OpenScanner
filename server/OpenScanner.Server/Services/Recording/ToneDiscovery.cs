using System.Numerics;

namespace OpenScanner.Server.Services;

/// <summary>Unconfirmed observations, separate from paging events and push notifications.</summary>
public record ToneCandidate(double ChannelFrequency, double FrequencyA, double FrequencyB,
    DateTime LastHeard, int Count);

public partial class ToneDetector
{
    internal const string DiscoverySetting = "FireToneDiscovery";
    private readonly List<ToneCandidate> _recent = new();
    private volatile bool _discovery;
    public bool DiscoveryEnabled => _discovery;

    public async Task LoadDiscoveryAsync() =>
        _discovery = await _db.GetSettingAsync(DiscoverySetting) == "true";

    public async Task SetDiscoveryAsync(bool enabled)
    {
        await _db.SetSettingAsync(DiscoverySetting, enabled ? "true" : "false");
        _discovery = enabled;
    }

    public ToneCandidate[] Observations()
    {
        lock (_recent) return _recent.ToArray();
    }

    private void Observe(StreamState stream, double a, double b)
    {
        if (stream.Frequency is not double mhz || mhz <= 0 || !_discovery) return;
        static bool Same(double x, double y) => x == y || Math.Abs(x - y) <= SamePitch * Math.Max(x, y);
        if (stream.Sets.Any(t => Same(t.FrequencyA, a) && Same(t.FrequencyB, b))) return;
        lock (_recent)
        {
            int index = _recent.FindIndex(t => t.ChannelFrequency == mhz &&
                Same(t.FrequencyA, a) && Same(t.FrequencyB, b));
            int count = index < 0 ? 1 : _recent[index].Count + 1;
            if (index >= 0) _recent.RemoveAt(index);
            _recent.Insert(0, new(mhz, Math.Round(a, 1), Math.Round(b, 1), _time.GetUtcNow().UtcDateTime, count));
            if (_recent.Count > 100) _recent.RemoveAt(100);
        }
    }

    /// <summary>
    /// How far, as a share of the pitch, one 50 ms estimate may sit from the tone's running
    /// average and still be the same tone. Some encoders wobble about ±2% (a page measured
    /// 547-567 Hz block to block), while neighbouring Quick Call II tones are ~3% apart.
    /// </summary>
    internal const double SamePitch = 0.025;

    // One tracker per receiving stream. Estimate the dominant pitch cheaply at 12 kHz,
    // then verify it against the full-rate signal so aliases and speech fail the purity test.
    private sealed class Discovery
    {
        private readonly Complex[] _fft = new Complex[2048];
        private double _pitch, _first;
        private int _frames, _gap;
        private bool _reported;

        private double Peak(ReadOnlySpan<float> block, double power)
        {
            const int stride = 4;
            const double bin = SampleRate / (stride * 2048.0);
            for (int j = 0; j < BlockSamples; j += stride)
                _fft[j / stride] = (block[j] + block[j+1] + block[j+2] + block[j+3]) * Window[j];
            Array.Clear(_fft, BlockSamples / stride, _fft.Length - BlockSamples / stride);
            FftSharp.FFT.Forward(_fft);
            int peak = 1;
            for (int k = 2; k <= 3200 / bin; k++)
                if (_fft[k].Magnitude > _fft[peak].Magnitude) peak = k;
            double l = _fft[peak-1].Magnitude, m = _fft[peak].Magnitude, r = _fft[peak+1].Magnitude;
            if (m <= 0 || l + r >= 2 * m) return 0;
            double hz = (peak + 0.5 * (l - r) / (l - 2 * m + r)) * bin;
            return hz >= 280 && hz <= 3100 && Purity(block, hz, power) >= 0.65 ? hz : 0;
        }

        public void Analyze(ToneDetector detector, StreamState stream, ReadOnlySpan<float> block, double power)
        {
            double hz = power >= MinRms * MinRms ? Peak(block, power) : 0;
            if (hz == 0)
            {
                if (++_gap > 4) { _frames = 0; _first = 0; }
                return;
            }
            _gap = 0;
            // 50 ms hops. A short first tone may precede a longer second tone.
            if (_frames == 0 || Math.Abs(hz - _pitch) > SamePitch * _pitch)
            {
                _first = !_reported && _frames is >= 10 and <= 35 ? _pitch : 0;
                _frames = 0;
                _reported = false;
            }
            _pitch += (hz - _pitch) / ++_frames;
            if (_reported) return;
            if (_first > 0 && _frames >= 18)
                detector.Observe(stream, _first, _pitch);
            else if (_first == 0 && _frames >= 38)
                detector.Observe(stream, _pitch, 0);
            else return;
            _reported = true;
        }
    }
}
