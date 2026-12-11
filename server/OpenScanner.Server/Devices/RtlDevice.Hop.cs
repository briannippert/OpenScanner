using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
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
        var args = $"-f {centerFreqMhz.ToString("F3", CultureInfo.InvariantCulture)}M -s {scanRate} {TuningArgs(hopChannel)} -b 1 -";

        _logger.LogInformation($"Starting Scanner: {centerFreqMhz:F3} MHz (Cmd: {binPath} {args})");

        var psi = new ProcessStartInfo(binPath, args)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        try 
        {
            _scannerProcess = Process.Start(psi);
            UpdateState(_state with { IsHardwareConnected = true });
        }
        catch (Exception ex)
        {
             _logger.LogError(ex, "Failed to start rtl_sdr scanner process");
             UpdateState(_state with { IsHardwareConnected = false });
             return 0;
        }

        if (_scannerProcess == null) return 0;

        // Monitor Stderr
        _ = Task.Run(async () => {
            try 
            {
                while (!token.IsCancellationRequested && !_scannerProcess.HasExited)
                {
                    var line = await _scannerProcess.StandardError.ReadLineAsync(token);
                    if (string.IsNullOrEmpty(line)) continue;
                    
                    _logger.LogInformation($"Scanner HW: {line}");

                    if (line.Contains("Found") || line.Contains("Using device")) 
                        UpdateState(_state with { IsHardwareConnected = true });
                    // rtl_sdr exits on its own here; RunScannerLoop backs off and retries.
                    if (line.Contains("No supported devices") || line.Contains("Failed to open"))
                        UpdateState(_state with { IsHardwareConnected = false });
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
        var baseStream = _scannerProcess.StandardOutput.BaseStream;
        var lastUpdate = DateTime.MinValue;
        var segmentStartTime = DateTime.UtcNow;

        long totalBytesRead = 0;
        try
        {
            while (!token.IsCancellationRequested)
            {
                // Watchdog: If ReadAsync hangs for > 5 seconds, we assume hardware stall
                using var watchdogCts = new CancellationTokenSource();
                var readTask = baseStream.ReadAsync(buffer, 0, buffer.Length, token);
                var timeoutTask = Task.Delay(5000, watchdogCts.Token);

                var completedTask = await Task.WhenAny(readTask, timeoutTask);
                if (completedTask == timeoutTask)
                {
                    bool isAlive = _scannerProcess != null && !_scannerProcess.HasExited;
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


                // Rate limit FFT updates (approx 50Hz)
                if ((DateTime.UtcNow - lastUpdate).TotalMilliseconds < 20) continue;
                lastUpdate = DateTime.UtcNow;

                // Warm-up: Skip first 200ms of data
                if ((DateTime.UtcNow - segmentStartTime).TotalMilliseconds < 50) continue;

                if (_iqDumpStream != null)
                {
                    await _iqDumpStream.WriteAsync(buffer, 0, bytesRead, token);
                }

                try 
                {
                    ProcessSamples(buffer, bytesRead, centerFreqMhz, scanRate);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error processing scanner samples");
                }
            }
        }
        catch (OperationCanceledException) 
        {
            // Normal segment end
        }
        catch (Exception ex) { _logger.LogError(ex, "Error in scan loop segment"); }
        finally
        {
            try { _scannerProcess?.Kill(true); } catch (Exception ex) { _logger.LogDebug(ex, "Failed to kill scanner process in finally"); }
            _scannerProcess = null;
        }
        return totalBytesRead;
    }

    /// <inheritdoc cref="ScanBanks.NudgeOffChannels"/>
    internal static double NudgeOffChannels(double center, List<Channel> sorted, double spreadMHz) =>
        ScanBanks.NudgeOffChannels(center, sorted, spreadMHz);

    private List<double> CalculateScanCenters(List<Channel> channels)
    {
        if (!channels.Any()) return new List<double>();
        
        var sorted = channels.OrderBy(c => c.Frequency).ToList();
        var centers = new List<double>();
        
        // Simple greedy clustering
        var currentCluster = new List<Channel>();
        currentCluster.Add(sorted[0]);
        
        for (int i = 1; i < sorted.Count; i++)
        {
            var c = sorted[i];
            // Use a conservative 0.5MHz spread
            if (c.Frequency - currentCluster[0].Frequency > 0.5)
            {
                // Close current cluster
                var center = (currentCluster.Min(x => x.Frequency) + currentCluster.Max(x => x.Frequency)) / 2.0;
                // Offset by 250kHz to be safely away from DC spike but well within bandwidth
                centers.Add(center + 0.25);
                
                currentCluster.Clear();
                currentCluster.Add(c);
            }
            else
            {
                currentCluster.Add(c);
            }
        }
        
        // Add last cluster
        if (currentCluster.Any())
        {
            var center = (currentCluster.Min(x => x.Frequency) + currentCluster.Max(x => x.Frequency)) / 2.0;
            // Offset by 250kHz
            centers.Add(center + 0.25);
        }
        
        return centers;
    }

    /// <summary>
    /// Calculate scan banks using a simple two-mode strategy:
    /// - FastScan: all channels span ≤ 2.4 MHz → single bank, SDR covers all simultaneously, runs continuously
    /// - FrequencyHop: channels span > 2.4 MHz → one bank per channel at its exact frequency, dwell-hop through each
    /// </summary>
    private List<ScanBank> CalculateScanBanks(List<Channel> channels) => ScanBanks.Build(channels, _logger);

    /// <summary>
    /// Bins per detection FFT. At the 1.024 MHz scan rate this is 1 kHz per bin, fine enough
    /// to resolve a 12.5 kHz channel across ~13 bins rather than guessing from one.
    /// </summary>
    private const int DetectionFftSize = 1024;

    /// <summary>Segments averaged per buffer. See <see cref="SpectrumEstimator.Estimate"/>.</summary>
    private const int DetectionSegments = 16;

    private void ProcessSamples(byte[] buffer, int length, double centerFreq, int sampleRate)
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
        UpdateState(_state with { RfSpectrum = spectrumPoints });
    }

        // Normalize (Empirical)
    private void CheckChannels(SpectrumEstimate spectrum, double centerFreq)
    {
        Channel? bestChannel = null;
        double bestSnr = double.NegativeInfinity;
        double maxDetectedDb = -100;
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
            if (db > maxDetectedDb) maxDetectedDb = db;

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
                bestChannel = channel;
            }
        }

        // Map dB to 0-100% (Assumes -60dB noise floor, 0dB max)
        double strength = Math.Clamp((maxDetectedDb + 60) / 60.0 * 100, 0, 100);
        UpdateState(_state with { CurrentSignalDb = maxDetectedDb, SignalStrength = strength });

        if (bestChannel != null)
        {
            _logger.LogInformation(
                $"Detected carrier on {bestChannel.AlphaTag} (SNR: {bestSnr:F1}dB over a " +
                $"{spectrum.NoiseFloorDb:F1}dB floor)");
            StopScanning();
            _recordingLockoutUntil = DateTime.UtcNow.AddSeconds(3);
            LockOn(bestChannel);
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
