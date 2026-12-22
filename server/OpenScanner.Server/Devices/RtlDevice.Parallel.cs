using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using OpenScanner.Server.Audio;
using OpenScanner.Server.DSP;
using OpenScanner.Server.Decoders;
using OpenScanner.Server.Models;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Services;
using OpenScanner.Server.Trunking;

namespace OpenScanner.Server.Devices;

// Fast scan: one wide capture, with every channel in it received at once.
public partial class RtlDevice
{
    // Keep every line available for RF troubleshooting without formatting or
    // writing decoder sync and idle traffic to the journal at Information.
    [LoggerMessage(Level = LogLevel.Debug, Message = "[{Channel}] {Line}")]
    private partial void LogDecoderMetadata(string channel, string line);

    /// <summary>
    /// Parallel FastScan: runs all channel decoders simultaneously using a single rtl_sdr
    /// wideband capture. Each channel is isolated via a C# DSP channelizer and fed to its
    /// own decoder. Activity is detected by actual decoder output, never missing transmission starts.
    /// </summary>
    private async Task RunParallelScan(ScanBank bank, List<Channel> channels, CancellationToken token)
    {
        // Select a sample rate that covers all channels and gives integer decimation to 48 kHz
        double spreadHz = bank.SpreadMHz * 1e6;
        int sampleRate = Channelizer.SelectSampleRate(spreadHz);
        var systems = channels.Where(c => c.P25Trunking && !c.EffectiveAvoid).ToList();
        if (systems.Count > 0)
        {
            // Hear as much of the system as one capture can.
            sampleRate = TrunkWindow.SampleRate;
            bank.CenterFrequency = TrunkWindow.Centre(bank.CenterFrequency, bank.Frequencies, TrunkCallsHeard(systems));
        }
        UpdateState(s => s with { CaptureCenterMHz = bank.CenterFrequency });
        int outputRate = 48000;

        _logger.LogInformation(
            $"Parallel FastScan: {channels.Count} channels, spread {bank.SpreadMHz:F2} MHz, " +
            $"sample rate {sampleRate / 1e6:F3} MHz, center {bank.CenterFrequency:F6} MHz");

        // Create a ChannelPipeline for each active channel
        var pipelines = new List<ChannelPipeline>();
        ChannelPipeline Create(Channel ch)
        {
            var pipeline = new ChannelPipeline(
                ch, sampleRate, outputRate, bank.CenterFrequency,
                _decoderFactory, _logger, _loggerFactory, _state.Squelch ?? DefaultSquelchSnrDb);

            // Wire up events
            var filter = ChannelPipeline.CreateNoiseReducer(ch);
            pipeline.OnAudio += (channel, audio) => HandleParallelAudio(channel, audio, filter);
            // Monitor-only audio is for the live stream: never recorded or tone-analysed.
            var monitorFilter = ChannelPipeline.CreateNoiseReducer(ch);
            pipeline.OnMonitorAudio += (channel, audio) => _mixer.Enqueue(channel.Frequency,
                monitorFilter?.Process(audio, _db.NfmNoiseReduction) ?? audio);
            pipeline.OnActivityEnded += HandleParallelActivityEnded;
            pipeline.OnMetadata += (channel, line) => LogDecoderMetadata(channel.AlphaTag, line);
            return pipeline;
        }

        var trunks = new List<TrunkFollower>();
        foreach (var ch in channels)
        {
            if (ch.EffectiveAvoid) continue;

            var pipeline = Create(ch);
            pipeline.OnActivity += HandleParallelActivity;
            pipeline.OnEncrypted += HandleParallelEncrypted;
            if (ch.P25Trunking)
            {
                TrunkFollower trunk = null!;
                trunk = new TrunkFollower(ch, bank.CenterFrequency, channels,
                    _trunkCallsHeard.GetOrAdd(ch.Frequency, _ => new()), call => OpenCall(trunk, call), CloseCall);
                pipeline.OnMetadata += (_, line) => trunk.OnControlLine(line);
                trunks.Add(trunk);
            }
            pipeline.Start(token);
            pipelines.Add(pipeline);
        }
        _trunks = trunks;
        _parallelPipelines = pipelines;

        ChannelPipeline OpenCall(TrunkFollower trunk, Channel call)
        {
            var pipeline = Create(call);
            pipeline.OnActivity += (channel, src, tgt, tone) =>
            {
                if (trunk.Identify(channel, src, tgt) is var (source, talkgroup)) HandleParallelActivity(channel, source, talkgroup, tone);
            };
            pipeline.OnEncrypted += (channel, label) =>
            {
                HandleParallelEncrypted(channel, label);
                trunk.OnEncrypted(channel);
            };
            _mixer.Open(call.Frequency, system: trunk.System.Frequency);
            pipeline.Start(token);
            return pipeline;
        }

        // Open each channel in the shared stereo mixer. Pan positions come from the plan-wide
        // layout the coordinator sets, so channels on different SDRs share one stereo field.
        foreach (var pipeline in pipelines)
        {
            _mixer.Open(pipeline.Channel.Frequency);
            var (left, right) = _mixer.PanFor(pipeline.Channel.Frequency);
            _logger.LogInformation(
                $"Parallel pan: {pipeline.Channel.AlphaTag} ({pipeline.Channel.Frequency} MHz) -> L={left:F2} R={right:F2}");
        }

        // Build initial parallel channel states for the UI
        UpdateParallelState();

        // Keep the capture alive. If rtl_sdr exits or stalls (the dongle dropped off USB,
        // say), relaunch it with backoff instead of leaving the scanner silently idle.
        // The channel pipelines are kept across relaunches.
        int failures = 0;
        try
        {
            while (!token.IsCancellationRequested)
            {
                await Task.Delay(250, token); // USB settle time
                long bytes = await RunParallelCapture(bank, sampleRate, channels, pipelines, trunks, token);
                if (token.IsCancellationRequested) break;

                // A capture that delivered data was a working device that later dropped:
                // retry promptly. Back off only while the device keeps failing to come up.
                failures = bytes > 0 ? 0 : failures + 1;
                var delay = ReconnectDelay(failures);
                UpdateState(s => s with { IsHardwareConnected = false });
                _logger.LogWarning($"SDR capture ended after {bytes} bytes; reconnecting in {delay.TotalSeconds:F0}s (attempt {failures + 1})");
                System.Threading.Interlocked.Increment(ref _restartCount);
                await Task.Delay(delay, token);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            // A new scan may already have installed its own pipelines. Ours are disposed either
            // way (skipping them leaked their decoder processes); the shared per-channel state
            // is only cleared while they are still the current ones.
            if (ReferenceEquals(_parallelPipelines, pipelines))
                StopParallelPipelines();
            else
                DisposeSupersededPipelines(pipelines, trunks);
        }
    }

    /// <summary>Calls heard about on each frequency, for all <paramref name="systems"/> together.</summary>
    private Dictionary<double, int> TrunkCallsHeard(IEnumerable<Channel> systems) =>
        systems.SelectMany(s => _trunkCallsHeard.GetValueOrDefault(s.Frequency)?.ToArray() ?? [])
            .GroupBy(c => c.Key).ToDictionary(g => g.Key, g => g.Sum(c => c.Value));

    /// <summary>A followed call is over: release everything kept for its frequency.</summary>
    private void CloseCall(TrunkFollower.Call call)
    {
        double key = call.Channel.Frequency;
        _logger.LogInformation("[Trunk] {System}: talkgroup {Talkgroup} ended on {Frequency:F5} MHz", call.Channel.AlphaTag, call.Talkgroup, key);
        if (_parallelActivityTimeouts.TryRemove(key, out var activity)) activity.Cancel();
        if (_parallelEncrypted.TryRemove(key, out var encrypted)) encrypted.Timer.Cancel();
        _parallelLastAudioReset.TryRemove(key, out _);
        _parallelLastTones.TryRemove(key, out var tone);
        _recordingService.StopParallelRecording(key, tone);
        _mixer.Close(key);
        _toneDetector.ResetStream(key);
    }

    /// <summary>
    /// Opens decoders for newly announced calls, and gives each the moments of the capture it missed.
    /// </summary>
    private void UpdateTrunks(List<TrunkFollower> trunks, IqHistory history)
    {
        foreach (var trunk in trunks)
        {
            try
            {
                var opened = trunk.Update();
                if (opened.Count == 0) continue;
                var missed = history.ToArray();
                foreach (var call in opened)
                {
                    _logger.LogInformation("[Trunk] {System}: following talkgroup {Talkgroup} to {Frequency:F5} MHz, {Phase}",
                        trunk.System.AlphaTag, call.Talkgroup, call.Channel.Frequency, call.Channel.IsP25Phase2 ? $"Phase 2 slot {call.Channel.P25Slot}" : "Phase 1");
                    const int block = 1 << 18;
                    for (int at = 0; at < missed.Length; at += block)
                        call.Pipeline.ProcessIQ(missed[at..Math.Min(at + block, missed.Length)], Math.Min(block, missed.Length - at));
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Error following calls on {System}", trunk.System.AlphaTag); }
        }
    }

    /// <summary>
    /// Moves the capture if most of a trunked system's calls turn out to be outside it. Waits until
    /// nothing is being received, since every channel on this SDR restarts.
    /// </summary>
    /// <returns>Whether this scan has been replaced.</returns>
    private bool RecentreForTrunks(ScanBank bank, List<Channel> channels, List<ChannelPipeline> pipelines, List<TrunkFollower> trunks)
    {
        if (pipelines.Any(p => p.IsActive || _recordingService.IsChannelRecording(p.Channel.Frequency)) || trunks.Any(t => t.Calls.Length > 0)) return false;
        var heard = TrunkCallsHeard(trunks.Select(t => t.System));
        double centre = TrunkWindow.Centre(bank.CenterFrequency, bank.Frequencies, heard);
        if (!TrunkWindow.IsWorthMoving(bank.CenterFrequency, centre, heard)) return false;

        _logger.LogInformation("[Trunk] Moving the capture from {From:F4} to {To:F4} MHz to hear more calls", bank.CenterFrequency, centre);
        StopScanning();
        StartParallelScan(bank, channels, NewScan());
        return true;
    }

    private void StartParallelScan(ScanBank bank, List<Channel> channels, CancellationToken token) =>
        Task.Run(() => RunParallelScan(bank, channels, token), token);

    /// <summary>
    /// Backoff between SDR reconnect attempts: 1s, 2s, 4s ... capped at 30s.
    /// </summary>
    internal static TimeSpan ReconnectDelay(int consecutiveFailures) =>
        TimeSpan.FromSeconds(Math.Min(30, 1 << Math.Min(consecutiveFailures, 5)));

    /// <summary>Run in place of rtl_sdr by tests.</summary>
    internal string? CaptureProgram { get; init; }

    /// <summary>
    /// Runs one rtl_sdr wideband capture for parallel scan, feeding every channel pipeline
    /// until the process exits, stalls, or the token is cancelled. Returns the bytes read.
    /// </summary>
    private async Task<long> RunParallelCapture(ScanBank bank, int sampleRate, List<Channel> channels,
        List<ChannelPipeline> pipelines, List<TrunkFollower> trunks, CancellationToken token)
    {
        var binPath = CaptureProgram ?? PlatformTools.RtlSdr;
        var args = $"-f {SdrTuning.CenterHz(bank.CenterFrequency)} -s {sampleRate} {TuningArgs()} -b 1 -";
        _logger.LogInformation($"Parallel Scanner: {binPath} {args}");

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
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to start rtl_sdr for parallel scan");
            return 0;
        }

        if (process == null) return 0;
        _scannerProcess = process;

        // Monitor stderr for hardware messages. A missing device makes rtl_sdr exit on its
        // own; the caller's reconnect loop handles that, so don't cancel the scan here.
        _ = Task.Run(async () =>
        {
            try
            {
                while (!token.IsCancellationRequested && !process.HasExited)
                {
                    var line = await process.StandardError.ReadLineAsync(token);
                    if (string.IsNullOrEmpty(line)) continue;
                    _logger.LogInformation($"Scanner HW: {line}");

                    if (line.Contains("No supported devices") || line.Contains("Failed to open"))
                        UpdateState(s => s with { IsHardwareConnected = false });
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { _logger.LogDebug(ex, "Error monitoring scanner stderr"); }
        }, token);

        // Main IQ distribution loop
        const int bufferSize = 65536;
        var batch = new FastScanBatch(pipelines.Count, Environment.ProcessorCount);
        var receiving = pipelines;
        var history = trunks.Count > 0 ? new IqHistory(sampleRate) : null;
        var lastTrunkCheck = DateTime.UtcNow;
        // One spare byte: a read can end between an I and its Q. That byte is carried to the
        // front of the next read; dropping it would swap I and Q, mirroring the spectrum, for
        // the rest of the capture.
        var buffer = new byte[bufferSize + 1];
        int carried = 0;
        var baseStream = process.StandardOutput.BaseStream;
        var overload = _overload;
        var lastFftUpdate = DateTime.MinValue;
        var lastMeterUpdate = DateTime.MinValue;
        var segmentStartTime = DateTime.UtcNow;

        // FFT parameters for spectrum display (reuse existing logic)
        int fftScanRate = sampleRate; // Use actual sample rate for FFT calculations

        long totalBytesRead = 0;
        try
        {
            while (!token.IsCancellationRequested)
            {
                // Watchdog
                using var watchdogCts = new CancellationTokenSource();
                var readTask = FastScanBatch.ReadAsync(baseStream, buffer.AsMemory(carried, bufferSize), sampleRate, token).AsTask();
                var timeoutTask = Task.Delay(5000, watchdogCts.Token);

                var completedTask = await Task.WhenAny(readTask, timeoutTask);
                if (completedTask == timeoutTask)
                {
                    _logger.LogWarning($"Parallel scanner stalled. Process alive: {!process.HasExited}.");
                    break;
                }

                watchdogCts.Cancel();
                var bytesRead = await readTask;
                if (bytesRead <= 0) break;

                if (totalBytesRead == 0)
                    UpdateState(s => s with { IsHardwareConnected = true });
                totalBytesRead += bytesRead;
                System.Threading.Interlocked.Add(ref _totalBytesRead, bytesRead);

                // Warm-up: skip first 50ms, still keeping I/Q alignment.
                if ((DateTime.UtcNow - segmentStartTime).TotalMilliseconds < 50)
                {
                    int skipped = carried + bytesRead;
                    carried = skipped & 1;
                    if (carried == 1) buffer[0] = buffer[skipped - 1];
                    continue;
                }

                // IQ dump support: the raw bytes, exactly as read.
                DumpIq(buffer, carried, bytesRead);

                int available = carried + bytesRead;
                int iqBytes = available & ~1;
                carried = available - iqBytes;

                // Distribute IQ to ALL channel pipelines (never skip - audio data must be continuous)
                if (!ReferenceEquals(_parallelPipelines, pipelines)) break;
                if (trunks.Count > 0)
                {
                    receiving = [.. pipelines, .. trunks.SelectMany(t => t.Calls).Select(c => c.Pipeline)];
                    if (receiving.Count != batch.ChannelCount) batch = new FastScanBatch(receiving.Count, Environment.ProcessorCount);
                }
                DistributeIQ(receiving, batch, buffer, iqBytes);
                if (history != null)
                {
                    history.Append(buffer.AsSpan(0, iqBytes));
                    UpdateTrunks(trunks, history);
                    if ((DateTime.UtcNow - lastTrunkCheck).TotalSeconds >= 5)
                    {
                        lastTrunkCheck = DateTime.UtcNow;
                        if (RecentreForTrunks(bank, channels, pipelines, trunks)) break;
                    }
                }
                overload.Observe(buffer.AsSpan(0, iqBytes), sampleRate, Environment.TickCount64);

                // Rate-limited FFT for spectrum display (~50 Hz)
                if ((DateTime.UtcNow - lastFftUpdate).TotalMilliseconds >= 20)
                {
                    lastFftUpdate = DateTime.UtcNow;
                    try
                    {
                        ProcessSamplesForSpectrum(buffer, iqBytes, bank.CenterFrequency, fftScanRate);
                    }
                    catch (Exception ex) { _logger.LogError(ex, "Error processing spectrum"); }
                }

                // Rate-limited signal meter update (~5 Hz)
                if ((DateTime.UtcNow - lastMeterUpdate).TotalMilliseconds >= 200)
                {
                    lastMeterUpdate = DateTime.UtcNow;
                    UpdateParallelState();
                }

                if (carried == 1) buffer[0] = buffer[iqBytes];
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _logger.LogError(ex, "Error in parallel scan loop"); }
        finally
        {
            try { process.Kill(true); } catch (Exception ex) { _logger.LogDebug(ex, "Failed to kill scanner process"); }
            process.Dispose();
            if (ReferenceEquals(_scannerProcess, process)) _scannerProcess = null;
        }
        return totalBytesRead;
    }

    /// <summary>
    /// Feed one IQ chunk to every parallel pipeline. Channelizing (the DSP-heavy part) runs
    /// across cores since each pipeline only reads the shared buffer and writes its own state.
    /// Dispatch (decoder feed, squelch, events) then runs sequentially on this thread, because
    /// the event handlers share the tone detector, scanner state and recording service.
    /// Both phases finish before the next read reuses <paramref name="buffer"/>.
    /// </summary>
    private void DistributeIQ(List<ChannelPipeline> pipelines, FastScanBatch batch, byte[] buffer, int bytesRead)
    {
        batch.ForEach(i => ChannelizeSafe(pipelines[i], buffer, bytesRead));

        foreach (var pipeline in pipelines)
        {
            try { pipeline.DispatchAudio(); }
            catch (Exception ex) { _logger.LogError(ex, $"Error in pipeline for {pipeline.Channel.AlphaTag}"); }
        }
    }

    private void ChannelizeSafe(ChannelPipeline pipeline, byte[] buffer, int bytesRead)
    {
        try { pipeline.ChannelizeIQ(buffer, bytesRead); }
        catch (Exception ex) { _logger.LogError(ex, $"Error channelizing {pipeline.Channel.AlphaTag}"); }
    }

    /// <summary>
    /// FFT spectrum calculation for UI display only (no carrier detection in parallel mode).
    /// </summary>
    private void ProcessSamplesForSpectrum(byte[] buffer, int length, double centerFreq, int sampleRate, int fftSize = DetectionFftSize)
    {
        // Fewer segments than the detection path: this only feeds the waterfall, and it runs at
        // ~50 Hz on top of every channel pipeline's own filtering.
        var spectrum = SpectrumEstimator.Estimate(buffer, length, sampleRate, fftSize, maxSegments: 4);
        if (spectrum == null) return;

        PublishSpectrum(spectrum, centerFreq, sampleRate);
    }

    /// <summary>
    /// Handle audio from a parallel channel pipeline. Enqueue the channel's mono samples for
    /// the stereo mixer (which sums all active channels into one panned stream) and route the
    /// same mono audio to per-channel recording.
    /// </summary>
    private void HandleParallelAudio(Channel channel, byte[] audio, NfmNoiseReducer? filter)
    {
        // Each channel gets its own tone-detection state: the detector is stateful, and
        // interleaving different channels' chunks into one state breaks Tone A -> Tone B
        // timing and sustained-tone runs.
        _toneDetector.ProcessAudio(audio, channel.Frequency);
        // MDC1200 is decoded per-channel inside each ChannelPipeline (analog modes),
        // which attributes the unit ID to the correct channel; the shared decoder here
        // could neither decode interleaved multi-channel audio nor attribute it.

        audio = filter?.Process(audio, _db.NfmNoiseReduction) ?? audio;

        // Enqueue mono samples for the mixer instead of broadcasting per-channel stereo. It knows
        // which channels are muted, but not which system a followed call belongs to.
        if (channel.TrunkSystem is not { } system || _db.Mutes?.Current.Sdr.Contains(system.Frequency) != true)
            _mixer.Enqueue(channel.Frequency, audio);

        // Route mono to multi-channel recording (recordings stay mono per channel)
        if (_recordingService.IsChannelRecording(channel.Frequency))
        {
            _recordingService.ProcessAudio(channel.Frequency, audio);

            // Keep the recording alive while audio is still flowing, not only on
            // decoder metadata/activity events. Otherwise a gap in metadata longer
            // than the 2s activity timeout finalizes the clip mid-transmission and
            // the next event starts a new one, splitting one over into ~2s chunks.
            // Throttled per channel to avoid re-arming the timer on every chunk.
            var now = DateTime.UtcNow;
            var last = _parallelLastAudioReset.TryGetValue(channel.Frequency, out var l) ? l : DateTime.MinValue;
            if ((now - last).TotalMilliseconds >= 500)
            {
                _parallelLastAudioReset[channel.Frequency] = now;
                ResetParallelActivityTimeout(channel);
            }
        }

        UpdateParallelStateThrottled();
    }

    /// <summary>
    /// Handle activity detection from a parallel channel pipeline.
    /// </summary>
    private void HandleParallelActivity(Channel channel, int? src, int? tgt, string? tone)
    {
        // A playable call has taken over from an encrypted one.
        if (_parallelEncrypted.TryRemove(channel.Frequency, out var encrypted)) encrypted.Timer.Cancel();

        // Track per-channel tones. An emergency stays flagged for the rest of the
        // transmission: a later tone (e.g. a fire tone-out) must not overwrite it.
        // The entry is removed when this channel's recording stops.
        var prevTone = _parallelLastTones.GetValueOrDefault(channel.Frequency);
        bool newEmergency = tone == "EMRG" && prevTone != "EMRG";
        if (tone != null && prevTone != "EMRG")
        {
            _parallelLastTones[channel.Frequency] = tone;
            if (tone == "EMRG")
                UpdateState(s => s with { LastDetectedTone = "EMRG" });
        }

        // Start recording if not already
        var rs = _recordingService;
        if (!rs.IsChannelRecording(channel.Frequency))
        {
            _logger.LogInformation("[Parallel] Activity on {Channel}: src={Source} tgt={Target} tone={Tone}",
                channel.AlphaTag, src, tgt, tone);
            rs.StartParallelRecording(channel, src, tgt, null);
        }
        else
        {
            // Already recording this channel: update the current SRC/TGT and, on a
            // talker change, append to the speaker chain (AppendSpeaker de-dupes
            // consecutive repeats). Mirrors the single-channel HandleActivity path.
            rs.UpdateSourceTarget(channel.Frequency, src, tgt);
            if (src.HasValue) rs.AppendSpeaker(channel.Frequency, src.Value);
        }

        // Once per transmission, after the recording exists so the event links to it.
        if (newEmergency)
            RaiseEmergencyEvent(channel, src, rs.RecordingIdFor(channel.Frequency));

        // Reset per-channel activity timeout
        ResetParallelActivityTimeout(channel);

        UpdateParallelState();
    }

    /// <summary>
    /// An encrypted call with no key is on a parallel channel: label it, and drop anything recorded
    /// of it before it was identified. The other channels carry on.
    /// </summary>
    private void HandleParallelEncrypted(Channel channel, string label)
    {
        var freq = channel.Frequency;
        if (_recordingService.IsChannelRecording(freq))
        {
            if (_parallelActivityTimeouts.TryGetValue(freq, out var activity)) activity.Cancel();
            _parallelLastTones.TryRemove(freq, out var lastTone);
            _recordingService.StopEncryptedRecording(freq, lastTone);
            _toneDetector.ClearAwaitingDispatch(freq);
        }

        var timer = _parallelEncrypted.TryGetValue(freq, out var current) ? current.Timer : new ActivityTimer();
        _parallelEncrypted[freq] = (label, timer);
        timer.Arm(EncryptedLabelMs, () =>
        {
            _parallelEncrypted.TryRemove(freq, out _);
            UpdateParallelState();
        });
        if (current.Label != label) _logger.LogInformation("[Parallel] Encrypted call on {Channel}: {Label}", channel.AlphaTag, label);
        UpdateParallelState();
    }

    /// <summary>
    /// Handle activity ending on a parallel channel (analog modes).
    /// </summary>
    private void HandleParallelActivityEnded(Channel channel)
    {
        _logger.LogInformation($"[Parallel] Activity ended on {channel.AlphaTag}");

        _parallelActivityTimeouts.TryGetValue(channel.Frequency, out var timer);
        // A page's dispatch often keys up a few seconds after the tones. Leave the recording
        // open for it: the timer armed by the last audio ends it if nothing follows.
        if (timer is { IsArmed: true } && _toneDetector.IsAwaitingDispatch(channel.Frequency))
        {
            UpdateParallelState();
            return;
        }

        // The recording is ending now, so its pending timeout must not fire into the next one.
        timer?.Cancel();
        StopParallelChannel(channel.Frequency);
    }

    private void StopParallelChannel(double frequency)
    {
        _parallelLastTones.TryRemove(frequency, out var lastTone);
        _recordingService.StopParallelRecording(frequency, lastTone);
        _toneDetector.ClearAwaitingDispatch(frequency);
        UpdateParallelState();
    }

    /// <summary>
    /// Reset the per-channel activity timeout. After 2s of no new activity events
    /// (<see cref="ToneHoldMs"/> while a page's dispatch is awaited), stop recording for that channel. Called concurrently from the decoder's audio and
    /// metadata readers; <see cref="ActivityTimer"/> keeps only the latest arm live.
    /// </summary>
    private void ResetParallelActivityTimeout(Channel channel)
    {
        var timer = _parallelActivityTimeouts.GetOrAdd(channel.Frequency, _ => new ActivityTimer(_time));
        int delayMs = _toneDetector.IsAwaitingDispatch(channel.Frequency) ? ToneHoldMs : ActivityTimeoutMs;
        timer.Arm(delayMs, () =>
        {
            _logger.LogInformation($"[Parallel] Activity timeout on {channel.AlphaTag}");
            StopParallelChannel(channel.Frequency);
        });
    }

    /// <summary>
    /// Build and broadcast the ParallelChannelState array to the UI.
    /// </summary>
    private long _lastParallelStateTicks;

    /// <summary>
    /// Per-audio-chunk variant of <see cref="UpdateParallelState"/>: audio arrives for every
    /// active channel on every IQ chunk (~70 Hz each), and rebuilding the state array that often
    /// is wasted work since the broadcaster sends at most every 100 ms. Activity start/end and
    /// the 5 Hz meter tick still call the unthrottled version, so transitions are not delayed.
    /// </summary>
    private void UpdateParallelStateThrottled()
    {
        long now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastParallelStateTicks) < 100) return;
        Interlocked.Exchange(ref _lastParallelStateTicks, now);
        UpdateParallelState();
    }

    private void UpdateParallelState()
    {
        if (_parallelPipelines == null) return;

        var trunks = _trunks;
        var states = _parallelPipelines.Select(p => trunks?.FirstOrDefault(t => ReferenceEquals(t.System, p.Channel)) is { } trunk
            ? TrunkedState(p, trunk) : new ParallelChannelState(
            Channel: p.Channel,
            IsActive: p.IsActive,
            SignalStrength: p.SignalLevelDb,
            IsRecording: _recordingService.IsChannelRecording(p.Channel.Frequency),
            SourceID: null,
            TargetID: null,
            SpeakerChain: null,
            CurrentTone: _parallelLastTones.GetValueOrDefault(p.Channel.Frequency),
            MeasuredOffsetHz: p.MeasuredOffsetHz,
            Quality: p.Diagnostics.Quality,
            Calibration: p.Diagnostics.Reading,
            DeviceId: DeviceId,
            EncryptedCall: _parallelEncrypted.TryGetValue(p.Channel.Frequency, out var enc) ? enc.Label : null
        ) { CurrentSignalDb = p.MeasuredPowerDb, SnrDb = p.Diagnostics.SnrDb }).ToArray();

        UpdateState(s => s with { ParallelChannels = states, ClippedPercent = _overload.ClippedPercent });
    }

    /// <summary>A trunked system is shown as one channel, which is active while any of its calls is.</summary>
    private ParallelChannelState TrunkedState(ChannelPipeline control, TrunkFollower trunk)
    {
        var calls = trunk.Calls.OrderBy(c => c.StartedAt).ToList();
        var first = calls.FirstOrDefault(c => c.Pipeline.IsActive);
        var encrypted = calls.Select(c => _parallelEncrypted.TryGetValue(c.Channel.Frequency, out var e) ? e.Label : null).FirstOrDefault(l => l != null);
        var tones = calls.Select(c => _parallelLastTones.GetValueOrDefault(c.Channel.Frequency)).Where(t => t != null).ToList();
        return new ParallelChannelState(
            Channel: control.Channel,
            IsActive: first != null,
            SignalStrength: first?.Pipeline.SignalLevelDb ?? control.SignalLevelDb,
            IsRecording: calls.Any(c => _recordingService.IsChannelRecording(c.Channel.Frequency)),
            SourceID: first?.Source,
            TargetID: first?.Talkgroup,
            CurrentTone: tones.Contains("EMRG") ? "EMRG" : tones.FirstOrDefault(),
            MeasuredOffsetHz: first?.Pipeline.MeasuredOffsetHz,
            Quality: control.Diagnostics.Quality,
            DeviceId: DeviceId,
            EncryptedCall: encrypted)
        {
            CurrentSignalDb = (first?.Pipeline ?? control).MeasuredPowerDb,
            Trunk = trunk.GetState(c => new TrunkCallState(
                Math.Round(c.Channel.Frequency, 6), c.Channel.P25Slot, c.Talkgroup, c.Source, c.Pipeline.IsActive,
                _recordingService.IsChannelRecording(c.Channel.Frequency), c.Pipeline.SignalLevelDb)),
        };
    }
}
