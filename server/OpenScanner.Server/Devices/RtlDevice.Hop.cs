using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using OpenScanner.Server.Audio;
using OpenScanner.Server.DSP;
using OpenScanner.Server.Decoders;
using OpenScanner.Server.Models;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Services;

namespace OpenScanner.Server.Devices;

// Hopping: channels too far apart for one capture are visited in turn.
public partial class RtlDevice
{
    private async Task<long> RunSingleScanSegment(double centerFreqMhz, int sampleRate, CancellationToken token, Channel? hopChannel = null)
    {
        // Brief delay to allow the previous rtl_sdr process to fully release the USB device
        await Task.Delay(250, token);

        // Standard stable sample rate for R820T tuner
        int scanRate = 1024000; 
        var binPath = PlatformTools.RtlSdr;
        // -b 1: Use 1 buffer to reduce latency and improve startup reliability
        // A hop to a single channel captures at that channel's own gain class.
        var args = $"-f {SdrTuning.CenterHz(centerFreqMhz)} -s {scanRate} {TuningArgs(hopChannel)} -b 1 -";

        _logger.LogInformation($"Starting Scanner: {centerFreqMhz:F6} MHz (Cmd: {binPath} {args})");

        var psi = new ProcessStartInfo(binPath, args)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        Process? process;
        try 
        {
            process = Process.Start(psi);
            _scannerProcess = process;
            UpdateState(s => s with { IsHardwareConnected = true });
        }
        catch (Exception ex)
        {
             _logger.LogError(ex, "Failed to start rtl_sdr scanner process");
             UpdateState(s => s with { IsHardwareConnected = false });
             return 0;
        }

        if (process == null) return 0;

        // Monitor Stderr. The local process, not the field: the field is cleared, or holds the
        // next segment's process, by the time this reads it.
        _ = Task.Run(async () => {
            try 
            {
                while (!token.IsCancellationRequested)
                {
                    var line = await process.StandardError.ReadLineAsync(token);
                    if (line == null) break; // exited
                    if (line.Length == 0) continue;
                    
                    _logger.LogInformation($"Scanner HW: {line}");

                    if (line.Contains("Found") || line.Contains("Using device")) 
                        UpdateState(s => s with { IsHardwareConnected = true });
                    // rtl_sdr exits on its own here; RunScannerLoop backs off and retries.
                    if (line.Contains("No supported devices") || line.Contains("Failed to open"))
                        UpdateState(s => s with { IsHardwareConnected = false });
                }
            } 
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Error monitoring scanner stderr");
            }
        }, token);

        // Read Stdout
        var bufferSize = 16384 * 4; 
        var buffer = new byte[bufferSize];
        var baseStream = process.StandardOutput.BaseStream;
        // A pipe read can end between the I and Q bytes of a sample. That byte starts the next
        // read; dropping the alignment swapped I and Q from then on, mirroring the spectrum.
        int carried = 0;
        var overload = _overload;
        var lastUpdate = DateTime.MinValue;
        var segmentStartTime = DateTime.UtcNow;

        long totalBytesRead = 0;
        try
        {
            while (!token.IsCancellationRequested)
            {
                // Watchdog: If ReadAsync hangs for > 5 seconds, we assume hardware stall
                using var watchdogCts = new CancellationTokenSource();
                var readTask = baseStream.ReadAsync(buffer, carried, buffer.Length - carried, token);
                var timeoutTask = Task.Delay(5000, watchdogCts.Token);

                var completedTask = await Task.WhenAny(readTask, timeoutTask);
                if (completedTask == timeoutTask)
                {
                    bool isAlive = !process.HasExited;
                    _logger.LogWarning($"Scanner hardware stalled (No data for 5s). Process Alive: {isAlive}, Total Bytes: {totalBytesRead}. Restarting...");
                    // A stall with no data at all is counted by RunScannerLoop's backoff.
                    if (totalBytesRead > 0) System.Threading.Interlocked.Increment(ref _restartCount);
                    break;
                }

                // Data received, cancel the watchdog task
                watchdogCts.Cancel();
                var bytesRead = await readTask;
                if (bytesRead <= 0) 
                {
                    _logger.LogDebug("Scanner process stopped sending data.");
                    break;
                }

                totalBytesRead += bytesRead;
                System.Threading.Interlocked.Add(ref _totalBytesRead, bytesRead);

                int available = carried + bytesRead;
                int iqBytes = available & ~1;
                DumpIq(buffer, carried, bytesRead);

                // Spectrum analysis is rate-limited (about 50 Hz) and skips the first 50 ms of a
                // segment while the tuner settles. The dump gets every byte.
                bool settled = (DateTime.UtcNow - segmentStartTime).TotalMilliseconds >= 50;
                if (settled) overload.Observe(buffer.AsSpan(0, iqBytes), scanRate, Environment.TickCount64);
                bool analyze = (DateTime.UtcNow - lastUpdate).TotalMilliseconds >= 20 && settled;
                if (analyze)
                {
                    lastUpdate = DateTime.UtcNow;
                    try
                    {
                        ProcessSamples(buffer, iqBytes, centerFreqMhz, scanRate);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Error processing scanner samples");
                    }
                }
                carried = available - iqBytes;
                if (carried == 1) buffer[0] = buffer[iqBytes];
            }
        }
        catch (OperationCanceledException) 
        {
            // Normal segment end
        }
        catch (Exception ex) { _logger.LogError(ex, "Error in scan loop segment"); }
        finally
        {
            try { process.Kill(true); } catch (Exception ex) { _logger.LogDebug(ex, "Failed to kill scanner process in finally"); }
            Interlocked.CompareExchange(ref _scannerProcess, null, process);
            process.Dispose();
        }
        return totalBytesRead;
    }

    /// <summary>
    /// Bins per detection FFT. At the 1.024 MHz scan rate this is 1 kHz per bin, fine enough
    /// to resolve a 12.5 kHz channel across ~13 bins rather than guessing from one.
    /// </summary>
    private const int DetectionFftSize = 1024;

    /// <summary>Segments averaged per buffer. See <see cref="SpectrumEstimator.Estimate"/>.</summary>
    private const int DetectionSegments = 16;

    // Internal so tests can feed it samples without a dongle.
    internal void ProcessSamples(byte[] buffer, int length, double centerFreq, int sampleRate)
    {
        var spectrum = SpectrumEstimator.Estimate(
            buffer, length, sampleRate, DetectionFftSize, DetectionSegments);
        if (spectrum == null) return;

        PublishSpectrum(spectrum, centerFreq, sampleRate);
        CheckChannels(spectrum, centerFreq);
    }

    /// <summary>Pushes a spectrum estimate to the UI waterfall.</summary>
    private void PublishSpectrum(SpectrumEstimate spectrum, double centerFreq, int sampleRate)
    {
        var db = spectrum.ToDbArray();
        var spectrumPoints = new SpectrumPoint[db.Length];
        for (int i = 0; i < db.Length; i++)
        {
            double freqOffset = (i - db.Length / 2.0) * spectrum.BinWidthHz;
            spectrumPoints[i] = new SpectrumPoint((centerFreq * 1e6 + freqOffset) / 1e6, db[i]);
        }
        UpdateState(s => s with { RfSpectrum = spectrumPoints });
    }

    private void CheckChannels(SpectrumEstimate spectrum, double centerFreq)
    {
        Channel? bestChannel = null;
        double bestSnr = double.NegativeInfinity;
        double? maxDetectedDb = null;
        double? selectedDb = null;
        double squelchSnr = _state.Squelch ?? DefaultSquelchSnrDb;

        // Clean up old lockouts to prevent memory leak
        if (!_channelLockouts.IsEmpty)
        {
            var expiredLockouts = _channelLockouts.Where(kvp => DateTime.UtcNow >= kvp.Value).Select(kvp => kvp.Key).ToList();
            if (expiredLockouts.Any())
            {
                foreach (var key in expiredLockouts)
                {
                    if (_channelLockouts.TryRemove(key, out _))
                    {
                        _logger.LogDebug($"Removed expired lockout for frequency {key}");
                    }
                }
            }
        }

        // Only this SDR's channels: another SDR's channel can fall inside this capture's
        // bandwidth, and locking on to it here would steal it from the SDR that carries it.
        foreach (var channel in ScanChannels)
        {
            if (channel.EffectiveAvoid) continue;

            // Check for channel lockout
            if (_channelLockouts.TryGetValue(channel.Frequency, out var lockoutUntil) && DateTime.UtcNow < lockoutUntil)
            {
                _logger.LogInformation($"--> Channel {channel.AlphaTag} ({channel.Frequency} MHz) is currently locked out until {lockoutUntil:HH:mm:ss}. Skipping.");
                continue;
            }

            int binIndex = spectrum.BinForOffset((channel.Frequency - centerFreq) * 1e6);
            if (binIndex < 0) continue;

            // The residual DC spike is a single bin wide once the capture has been DC-blocked,
            // so only that bin is skipped. The old guard blanked three bins, and at the FFT
            // size in use that blinded a ~28 kHz window around the tuner centre — enough to
            // hide a channel outright when a FastScan bank happened to centre on one.
            if (binIndex == spectrum.FftSize / 2)
            {
                _logger.LogDebug(
                    $"{channel.AlphaTag} ({channel.Frequency} MHz) sits on the tuner centre; " +
                    "skipping its DC bin.");
                continue;
            }

            int halfWidth = spectrum.HalfWidthBins(ChannelBandwidthHz(channel));
            double snr = spectrum.ChannelSnrDb(binIndex, halfWidth);
            double db = spectrum.ChannelPowerDb(binIndex, halfWidth);
            if (maxDetectedDb == null || db > maxDetectedDb) maxDetectedDb = db;

            if (snr <= squelchSnr)
            {
                _channelHits[channel.Frequency] = 0;
                continue;
            }

            _channelHits[channel.Frequency] = _channelHits.GetValueOrDefault(channel.Frequency, 0) + 1;

            // Averaging 16 segments cut the per-bin variance by 16x, so a single reading is
            // now trustworthy on its own for anything comfortably above threshold. Only
            // marginal signals still wait for a second look.
            int hitsNeeded = snr > squelchSnr + 10 ? 1 : 2;

            if (_channelHits[channel.Frequency] >= hitsNeeded && snr > bestSnr)
            {
                bestSnr = snr;
                selectedDb = db;
                bestChannel = channel;
            }
        }

        // Map dB to 0-100% (Assumes -60dB noise floor, 0dB max)
        double strength = Math.Clamp(((maxDetectedDb ?? -100) + 60) / 60.0 * 100, 0, 100);
        UpdateState(s => s with { CurrentSignalDb = maxDetectedDb, SignalStrength = strength, ClippedPercent = _overload.ClippedPercent });

        if (bestChannel != null)
        {
            _logger.LogInformation(
                $"Detected carrier on {bestChannel.AlphaTag} (SNR: {bestSnr:F1}dB over a " +
                $"{spectrum.NoiseFloorDb:F1}dB floor)");
            StopScanning();
            _recordingLockoutUntil = DateTime.UtcNow.AddSeconds(3);
            LockOn(bestChannel, selectedDb);
        }
    }

    /// <summary>
    /// Occupied bandwidth of a channel by mode, used to decide how many FFT bins its energy
    /// is spread across. Analog FM stays at 25 kHz rather than assuming a narrowbanded system:
    /// integrating a slightly too-wide window costs a little noise, whereas integrating too
    /// narrow a one misses signal. A channel explicitly marked narrowband is integrated over
    /// 12.5 kHz, so its neighbour 12.5 kHz away no longer counts toward its power.
    /// </summary>
    private static double ChannelBandwidthHz(Channel channel) => channel.Mode?.ToUpperInvariant() switch
    {
        "P25" or "DMR" => 12500,
        "AM" => 10000,
        _ when string.Equals(channel.Bandwidth, "narrow", StringComparison.OrdinalIgnoreCase) => 12500,
        _ => 25000,
    };
}
