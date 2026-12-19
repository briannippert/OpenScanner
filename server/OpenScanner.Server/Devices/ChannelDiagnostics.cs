using OpenScanner.Server.Models;
using OpenScanner.Server.DSP;

namespace OpenScanner.Server.Devices;

/// <summary>FastScan measurements for one channel, reset when its pipeline is rebuilt.</summary>
internal sealed class ChannelDiagnostics(bool p25, P25AutoSelector? selector = null, bool phase2 = false, bool control = false)
{
    private readonly Queue<double> _offsets = new();
    private readonly Queue<bool> _links = new();
    private double? _floor;
    private long _lastSample, _lastCarrier, _lastLink;
    private bool _pending, _pendingLdu2, _pendingControl;
    private readonly Queue<bool> _ldu2 = new();
    private int _ldu2Errors;
    private int _errors;
    private ChannelQuality? _quality;
    private CalibrationReading? _reading;
    public ChannelQuality? Quality => Volatile.Read(ref _quality);
    public CalibrationReading? Reading => Volatile.Read(ref _reading);
    private readonly Queue<double> _callPeaks = new();
    private double? _callPeak;
    private object? _snr; // a boxed double, so it can be read from another thread in one piece
    /// <summary>How far above the idle noise the last few transmissions peaked: their median, in dB.</summary>
    public double? SnrDb => (double?)Volatile.Read(ref _snr);

    // DSD-FME prints one link-control result after a synchronized LDU1.
    // Keep LDU2 results separate. A valid link-control check can coexist with an LDU2 error.
    public void Metadata(string line)
    {
        if (!p25) return;
        if (phase2)
        {
            // Every Phase 2 control message carries its own check; dsd-fme names the ones that pass.
            if (!line.Contains("P25p2 ")) return;
            bool bad = line.Contains("R-S ERR") || line.Contains("CRC12 ERR") || line.Contains("CRC16 ERR");
            if (!bad && !line.Contains(" MAC_")) return;
            selector?.Report(!bad);
            AddLink(bad);
            return;
        }
        if (control)
        {
            // A Phase 1 control channel says nothing about messages that pass, so one is good unless
            // an error has been printed by the time the next one starts.
            bool failedCheck = line.Contains("CRC ERR");
            if (_pendingControl && (failedCheck || line.Contains("Sync:")))
            {
                _pendingControl = false;
                selector?.Report(!failedCheck);
                AddLink(failedCheck);
            }
            if (line.Contains("Sync:")) _pendingControl = line.Contains("TSBK");
            return;
        }
        if (line.Contains("Sync:"))
        {
            _pending = line.Contains("LDU1");
            _pendingLdu2 = line.Contains("LDU2");
            return;
        }
        if (_pendingLdu2 && (line.Contains("LDU2 FEC ERR") || line.Contains("LDU2 ALG ID:")))
        {
            _pendingLdu2 = false;
            bool error = line.Contains("LDU2 FEC ERR");
            selector?.Report(!error);
            _ldu2.Enqueue(error);
            if (error) _ldu2Errors++;
            if (_ldu2.Count > 100 && _ldu2.Dequeue()) _ldu2Errors--;
            PublishQuality();
        }
        if (!_pending) return;
        bool failed = line.Contains("LCW FEC ERR");
        if (!failed && !line.Contains("Group Voice Channel User") && !line.Contains("Unit to Unit Voice Channel User")) return;
        _pending = false;
        selector?.Report(!failed);
        AddLink(failed);
    }

    private void AddLink(bool failed)
    {
        _links.Enqueue(failed);
        if (failed) _errors++;
        if (_links.Count > 100 && _links.Dequeue()) _errors--;
        Interlocked.Exchange(ref _lastLink, Environment.TickCount64);
        PublishQuality();
    }

    private void PublishQuality() =>
        Volatile.Write(ref _quality, new ChannelQuality(_links.Count, _errors, _ldu2.Count, _ldu2Errors));

    private void EndCall()
    {
        if (_callPeak is not double peak) return;
        _callPeak = null;
        _callPeaks.Enqueue(peak);
        if (_callPeaks.Count > 9) _callPeaks.Dequeue();
        var sorted = _callPeaks.Order().ToArray();
        Volatile.Write(ref _snr, Math.Round(sorted[sorted.Length / 2], 1));
    }

    // Called at the channelizer's 100 ms meter cadence. An activity hang
    // includes silence, so require a carrier above the observed idle floor.
    public void Observe(long now, bool active, double power, double hz)
    {
        if (now - _lastSample < 95) return;
        _lastSample = now;
        if (_reading != null && now - _lastCarrier > 300_000)
            Volatile.Write(ref _reading, null);
        if (active && _floor is double idle) _callPeak = Math.Max(_callPeak ?? double.MinValue, power - idle);
        if (!active)
        {
            EndCall();
            if (power > -89) _floor = _floor is double floor ? Math.Min(power, floor + 0.03) : power;
            return;
        }
        if (_floor == null || power < _floor + 8 || !double.IsFinite(hz) || Math.Abs(hz) > 4000) return;
        long lastLink = Interlocked.Read(ref _lastLink);
        if (p25 && (lastLink == 0 || now - lastLink > 500)) return;
        if (now - _lastCarrier > 300_000) _offsets.Clear();
        _lastCarrier = now;
        _offsets.Enqueue(hz);
        if (_offsets.Count > 51) _offsets.Dequeue();
        var sorted = _offsets.ToArray();
        Array.Sort(sorted);
        double median = sorted[sorted.Length / 2];
        for (int i = 0; i < sorted.Length; i++) sorted[i] = Math.Abs(sorted[i] - median);
        Array.Sort(sorted);
        double mad = sorted[sorted.Length / 2];
        Volatile.Write(ref _reading, new CalibrationReading(sorted.Length, Math.Round(median, 1), Math.Round(mad, 1)));
    }
}
