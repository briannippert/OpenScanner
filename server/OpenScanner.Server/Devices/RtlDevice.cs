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
using OpenScanner.Server.Trunking;

namespace OpenScanner.Server.Devices;

/// <summary>
/// Drives one RTL-SDR dongle: scans the channels assigned to it, either all at once
/// (FastScan) or by hopping between them, and receives and records what it hears.
/// <see cref="RadioCoordinator"/> runs one per dongle and combines them into the radio
/// the rest of the app sees.
/// </summary>
public partial class RtlDevice : ISdrWorker
{
    private readonly IDatabase _db;
    private readonly ILogger<RtlDevice> _logger;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ToneDetector _toneDetector;
    private readonly Mdc1200Decoder _mdc;
    private readonly IDecoderFactory _decoderFactory;
    private readonly IRecordingService _recordingService;
    private readonly IChannelService _channelService;

    /// <inheritdoc />
    public event Action<ScannerState>? OnStateChanged;
    
    /// <inheritdoc />
    public event Action<RadioEvent>? OnNewEvent;

    private volatile ScannerState _state = new ScannerState("IDLE", 0);
    private bool _manualOverride = false;

    // Capture-watchdog diagnostics surfaced on the debug page.
    private int _restartCount;
    private long _totalBytesRead;
    private (DateTime When, long Bytes)? _lastThroughputSample;
    
    private string? _lastDetectedTone;
    // Normally 2s of silence ends a transmission. After a fire tone-out we use a
    // longer inactivity timeout until the dispatch voice has been heard, so the
    // pause before it keys up doesn't split it into a separate transmission —
    // the tone and the voice that follows stay one recording.
    private const int ActivityTimeoutMs = 2000;
    private const int ToneHoldMs = 10000;
    private const int EmergencyHoldMs = 6000;

    /// <summary>
    /// Default squelch, in dB of SNR above the measured noise floor. Squelch used to be an
    /// absolute dB level, which meant it silently changed meaning with the gain setting and
    /// with the FFT size. It is not persisted, so there is no stored value on the old scale
    /// to migrate.
    /// </summary>
    private const double DefaultSquelchSnrDb = 10.0;

    private DateTime _recordingLockoutUntil = DateTime.MinValue;
    private CancellationTokenSource? _scanCts;
    private Process? _scannerProcess;
    private Dictionary<double, int> _channelHits = new();
    private DateTime _scanStartTime;
    private CancellationTokenSource? _decodeCts;
    private IDecoder? _currentDecoder;
    // Gives up on a locked channel that goes quiet and resumes the scan.
    private readonly ActivityTimer _sessionTimeout;
    private readonly TimeProvider? _time;
    private readonly ActivityTimer _activityTimeout;
    private DateTime _lastActivityReset = DateTime.MinValue;

    // Guards the dump stream: the capture loop writes it while a controller starts or stops it.
    private readonly object _iqDumpLock = new();
    private FileStream? _iqDumpStream;

    // The channel whose decoder audio is open in the mixer while locked on.
    private double? _lockedAudioFrequency;
    private string? _iqDumpPath;
    
    // Audio buffering
    private readonly LinkedList<byte[]> _preRollBuffer = new();
    private const int PreRollMaxBytes = 96000 * 5; // ~5 seconds at 48kHz 16-bit to capture full transmission start

    private readonly ConcurrentDictionary<double, DateTime> _channelLockouts = new();

    // Parallel FastScan mode
    private List<ChannelPipeline>? _parallelPipelines;
    // The trunked systems among them, and how often each has used each frequency. The latter outlives
    // a scan: it decides where the next one is centred.
    private List<TrunkFollower>? _trunks;
    private readonly ConcurrentDictionary<double, ConcurrentDictionary<double, int>> _trunkCallsHeard = new();
    private readonly ConcurrentDictionary<double, ActivityTimer> _parallelActivityTimeouts = new();
    // Per-channel throttle for the audio-driven activity-timeout reset (mirrors
    // the single-channel _lastActivityReset throttle) to avoid task churn.
    private readonly ConcurrentDictionary<double, DateTime> _parallelLastAudioReset = new();
    private readonly ConcurrentDictionary<double, string?> _parallelLastTones = new();
    // Live audio goes to the mixer shared by every SDR, which sums all open channels into
    // one panned stereo stream. Without it, simultaneous channels would broadcast independent
    // chunks that the browser scheduler serializes end-to-end (garbled overlapping audio).
    private readonly AudioMixer _mixer;

    // What this SDR carries. Null until the coordinator assigns it, in which case the
    // worker scans every non-avoided channel (single-SDR behaviour, and what tests use).
    private DeviceAssignment? _assignment;
    // Replaced with each assignment, so clipping at an old gain is forgotten when the gain changes.
    // Captures keep the one they started with; one still shutting down can't write to the new one.
    private volatile OverloadMeter _overload = new();
    private volatile bool _running;
    private readonly object _stateLock = new();

    // Encrypted calls the channel has no key for. Labels are cleared EncryptedLabelMs after the last report.
    private const int EncryptedLabelMs = 3000;
    // How long a scan stays on one, so the label can be read, and then how long it skips the channel.
    private const int EncryptedStayMs = 2000;
    private const int EncryptedSkipSeconds = 10;
    private readonly ActivityTimer _encryptedLabelTimer = new();
    private readonly ActivityTimer _encryptedLeaveTimer = new();
    private readonly ConcurrentDictionary<double, (string Label, ActivityTimer Timer)> _parallelEncrypted = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="RtlDevice"/> class.
    /// </summary>
    /// <param name="db">Database, for persisting signaling events.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="loggerFactory">Logger factory, for per-channel pipelines.</param>
    /// <param name="toneDetector">The shared fire-tone detector; this worker uses its own keyed streams.</param>
    /// <param name="mdc">This worker's own MDC1200 decoder, for the channel it is locked on to.</param>
    /// <param name="decoderFactory">Creates voice decoders.</param>
    /// <param name="recordingService">Records transmissions.</param>
    /// <param name="channelService">The channel list, for manual holds and unassigned operation.</param>
    /// <param name="mixer">The audio mixer shared by every SDR.</param>
    /// <param name="deviceId">The dongle this worker drives (<see cref="SdrDeviceConfig.Id"/>).</param>
    public RtlDevice(
        IDatabase db,
        ILogger<RtlDevice> logger,
        ILoggerFactory loggerFactory,
        ToneDetector toneDetector,
        Mdc1200Decoder mdc,
        IDecoderFactory decoderFactory,
        IRecordingService recordingService,
        IChannelService channelService,
        AudioMixer mixer,
        string deviceId = SdrManager.DefaultDeviceId,
        TimeProvider? time = null)
    {
        _time = time;
        _sessionTimeout = new ActivityTimer(time);
        _activityTimeout = new ActivityTimer(time);
        _db = db;
        _logger = logger;
        _loggerFactory = loggerFactory;
        _toneDetector = toneDetector;
        _mdc = mdc;
        _decoderFactory = decoderFactory;
        _recordingService = recordingService;
        _channelService = channelService;
        _mixer = mixer;
        DeviceId = deviceId;
        _state = new ScannerState("IDLE", 0);

        // Without an assignment (one SDR, nothing planned yet) the persisted legacy tuning
        // applies. Gain: dB, or 0/absent = AUTO (tuner AGC). Ppm: 0/absent = uncorrected.
        _state = _state with
        {
            Gain = ReadNumericSetting("SdrGain"),
            Ppm = ReadNumericSetting("SdrPpm"),
        };

        // The tone detector is shared by every SDR. Each worker feeds it keyed streams (one
        // per channel) and reacts only to detections on channels it is carrying.
        _toneDetector.OnStreamToneDetected += HandleStreamTone;

        _mdc.OnPacket += (pkt) => {
            // Treat the MDC1200 unit ID like a P25 radio ID: attribute it to the current
            // transmission via the normal activity path so it lands on the recording's
            // SourceID, rather than logging a separate signaling event.
            if (_state.CurrentChannel != null)
                HandleActivity(_state.CurrentChannel, src: pkt.UnitId, tone: pkt.IsEmergency ? "EMRG" : null);
        };
    }

    /// <inheritdoc />
    public string DeviceId { get; }

    /// <inheritdoc />
    public DeviceAssignment? Assignment => _assignment;

    /// <summary>
    /// The channels this SDR scans: its assignment, or every non-avoided channel when it has none.
    /// </summary>
    private List<Channel> ScanChannels
    {
        get
        {
            var channels = _assignment != null
                ? _assignment.Channels.ToList()
                : _channelService.Channels.Where(c => !c.EffectiveAvoid).ToList();
            // Too spread out for one capture, so this SDR hops. A control channel is always on the
            // air: the scan would stop on it and never leave, without following anything.
            if (channels.Count > 1 && channels.Any(c => c.P25Trunking)
                && !ScanBanks.Fits(channels.Min(c => c.Frequency), channels.Max(c => c.Frequency)))
                return channels.Where(c => !c.P25Trunking).ToList() is { Count: > 0 } others ? others : channels[..1];
            return channels;
        }
    }

    /// <inheritdoc />
    public void Assign(DeviceAssignment assignment, int? deviceIndex)
    {
        _assignment = assignment;
        _overload = new OverloadMeter();
        _deviceIndex = deviceIndex;
        UpdateState(s => s with {
            Gain = assignment.GainFor(),
            ClippedPercent = null,
            Ppm = assignment.Device.Ppm,
        });

        // Gain, ppm, device and channels are all baked into the capture at launch, so a
        // running scan restarts to pick the new assignment up. A manual hold or debug sweep
        // is left alone; the assignment applies when it ends.
        if (_running && !_manualOverride && _state.Status != "DEBUG")
        {
            StopScanning();
            StopDecoding();
            UpdateState(s => s with {
                Status = "IDLE", CurrentFrequency = null, CurrentChannel = null,
                SignalStrength = 0, ManualHoldFrequency = null, ParallelChannels = null,
            });
            StartScanningSoon();
        }
    }

    /// <summary>
    /// A fire tone was detected on one of the shared detector's keyed streams. Act on it only
    /// if the channel is this SDR's: one of its parallel channels, or the one it is locked to.
    /// </summary>
    private void HandleStreamTone(FireToneSet tone, double freq)
    {
        var parallel = _parallelPipelines?.FirstOrDefault(p => p.Channel.Frequency == freq)?.Channel
            ?? _trunks?.SelectMany(t => t.Calls).FirstOrDefault(c => c.Channel.Frequency == freq)?.Channel;
        if (parallel != null)
        {
            // Same as a tone heard on a parallel channel's decoder: record it with the tone
            // label and keep the clip open for the dispatch voice that follows.
            HandleParallelActivity(parallel, null, null, tone.Name);
            RaiseRadioEvent(new RadioEvent
            {
                Type = "TONE_OUT",
                Label = tone.Name,
                ToneA = tone.FrequencyA,
                ToneB = tone.FrequencyB
            }, parallel);
            return;
        }

        var locked = _state.CurrentChannel;
        if (_currentDecoder == null || locked == null || Math.Abs(locked.Frequency - freq) > 0.0001) return;

        // An emergency stays the transmission's flag; the tone-out is still logged as an event.
        if (_lastDetectedTone != "EMRG") _lastDetectedTone = tone.Name;
        // Extend the current recording's stop timer now so that if the tone is the last
        // audio before the carrier drops, we still wait the full hold (measured from the tone
        // ending) for the dispatch voice to follow.
        if (IsRecordingLockedChannel) ScheduleStopTimeout();
        UpdateState(s => s with { LastDetectedTone = tone.Name });
        RaiseRadioEvent(new RadioEvent
        {
            Type = "TONE_OUT",
            Label = tone.Name,
            ToneA = tone.FrequencyA,
            ToneB = tone.FrequencyB
        }, locked);
    }

    /// <summary>Whether the channel this SDR is locked on to is being recorded.</summary>
    private bool IsRecordingLockedChannel =>
        _state.CurrentChannel is { } ch && _recordingService.IsChannelRecording(ch.Frequency);

    /// <inheritdoc />
    public void Dispose()
    {
        _toneDetector.OnStreamToneDetected -= HandleStreamTone;
        Stop();
        StopDumping();
    }

    /// <inheritdoc />
    public ScannerState GetState() => _state;

    /// <inheritdoc />
    public RadioDiagnostics GetDiagnostics()
    {
        // Throughput = bytes read since the previous call, over elapsed wall time.
        var now = DateTime.UtcNow;
        var bytes = System.Threading.Interlocked.Read(ref _totalBytesRead);
        double kbPerSec = 0;
        if (_lastThroughputSample is { } prev)
        {
            var elapsed = (now - prev.When).TotalSeconds;
            if (elapsed > 0) kbPerSec = (bytes - prev.Bytes) / 1024.0 / elapsed;
        }
        _lastThroughputSample = (now, bytes);
        return new RadioDiagnostics(_restartCount, Math.Round(Math.Max(0, kbPerSec), 1));
    }

    /// <inheritdoc />
    public void SetSquelch(double db)
    {
        UpdateState(s => s with { Squelch = db });
        // Running pipelines read their threshold live; push the new one to them.
        if (_parallelPipelines is { } pipelines)
            foreach (var pipeline in pipelines) pipeline.SquelchDb = db;
        if (_currentDecoder is InProcessAnalogDecoder analog) analog.SquelchDb = db;
        _logger.LogInformation($"Squelch set to {db}dB SNR");
    }

    /// <inheritdoc />
    public bool Monitor(double frequency, TimeSpan duration)
    {
        var until = duration > TimeSpan.Zero ? DateTime.UtcNow + duration : DateTime.MinValue;

        // Parallel FastScan: every channel in the bank has its own pipeline.
        if (_parallelPipelines is { } pipelines)
        {
            foreach (var pipeline in pipelines)
            {
                if (Math.Abs(pipeline.Channel.Frequency - frequency) > 0.0001) continue;
                pipeline.MonitorUntil = until;
                _logger.LogInformation($"Monitor {(duration > TimeSpan.Zero ? $"on for {duration.TotalSeconds:F0}s" : "off")}: {pipeline.Channel.AlphaTag}");
                return true;
            }
        }

        // Hop mode: only the channel this SDR is locked or held on is being received.
        if (_currentDecoder is InProcessAnalogDecoder analog &&
            _state.CurrentChannel is { } current &&
            Math.Abs(current.Frequency - frequency) <= 0.0001)
        {
            analog.MonitorUntil = until;
            // Don't let the no-activity timeout resume scanning while the user is listening.
            if (!_manualOverride && duration > TimeSpan.Zero)
                RestartSessionTimeout((int)duration.TotalMilliseconds + 2000);
            _logger.LogInformation($"Monitor {(duration > TimeSpan.Zero ? $"on for {duration.TotalSeconds:F0}s" : "off")}: {current.AlphaTag}");
            return true;
        }

        return false;
    }

    private double? ReadNumericSetting(string key)
    {
        var raw = _db.GetSettingAsync(key).GetAwaiter().GetResult();
        return double.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }

    /// <summary>Formats a number for a command-line argument, immune to the host locale.</summary>
    private static string Num(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>
    /// The rtl_sdr/rtl_fm tuning arguments shared by every capture: tuner gain and crystal
    /// error correction. Both tools spell these the same way and both treat "-g 0" as AUTO.
    /// </summary>
    private string TuningArgs(Channel? channel = null) => CurrentTuning(channel).CaptureArgs();

    /// <summary>
    /// The front-end settings for a capture, also handed to a decoder's own rtl_fm. A hopping
    /// SDR captures one channel at a time, so it can use that channel's own gain class;
    /// a FastScan SDR uses the gain for its whole mix.
    /// </summary>
    private SdrTuning CurrentTuning(Channel? channel = null) =>
        _assignment != null
            ? new(_assignment.GainFor(channel), _assignment.Device.Ppm, _deviceIndex)
            : new(_state.Gain ?? 0, _state.Ppm ?? 0, _deviceIndex);

    /// <summary>
    /// The librtlsdr index of the dongle this device drives, or null for the default (index 0).
    /// Single-device installs leave it null, which keeps the command lines unchanged.
    /// Takes effect on the next capture launch.
    /// </summary>
    internal int? DeviceIndex { get => _deviceIndex; set => _deviceIndex = value; }
    private int? _deviceIndex;

    /// <inheritdoc />
    public void Start()
    {
        _running = true;
        if (_state.Status != "IDLE") return;
        _manualOverride = false;
        _logger.LogInformation($"Starting scanner on SDR {DeviceId}...");
        StartScanning();
    }

    /// <inheritdoc />
    public void Stop()
    {
        _running = false;
        _sessionTimeout.Cancel();
        StopScanning();
        StopDecoding();
        UpdateState(s => s with { 
            Status = "IDLE", 
            CurrentFrequency = null, 
            CurrentChannel = null, 
            SignalStrength = 0,
            ManualHoldFrequency = null,
            ParallelChannels = null
        });
    }

    /// <inheritdoc />
    public void HoldFrequency(double freq)
    {
        var channel = _channelService.Channels.FirstOrDefault(c => Math.Abs(c.Frequency - freq) < 0.001);
        if (channel == null) return;

        _logger.LogInformation($"Manual hold on {channel.AlphaTag}");
        _manualOverride = true;
        _sessionTimeout.Cancel();

        StopScanning();
        StopDecoding();

        _recordingLockoutUntil = DateTime.UtcNow.AddSeconds(3);
        UpdateState(s => s with { ManualHoldFrequency = freq });
        if (channel.P25Trunking)
        {
            // Holding a system means hearing only its calls, wherever they go.
            UpdateState(s => s with { Status = "SCANNING", CurrentFrequency = null, CurrentChannel = null, SignalStrength = 0, ParallelChannels = null });
            StartParallelScan(ScanBanks.Build([channel], _logger)[0], [channel], NewScan());
            return;
        }
        LockOn(channel);
    }

    /// <inheritdoc />
    public void StartDebugSpectrum(double freq, double? gain = null)
    {
        var targetGain = gain ?? 40; // Default to 40dB for debug
        var gainStr = targetGain == 0 ? "AUTO" : $"{targetGain} dB";
        _logger.LogInformation($"Starting RF Spectrum Debug at {freq} MHz (Gain: {gainStr})");
        _manualOverride = true;

        StopScanning();
        StopDecoding();

        // Deliberately does not touch _state.Gain: that field is the *configured* tuner gain
        // and drives every capture's -g. The debug sweep's gain is a transient argument.
        UpdateState(s => s with { Status = "DEBUG", CurrentFrequency = freq, ManualHoldFrequency = freq, RfSpectrum = null });

        var token = NewScan();

        Task.Run(async () => {
            try 
            {
                await RunDebugSpectrumLoop(freq, targetGain, token);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in Debug Spectrum Loop");
                UpdateState(s => s with { Status = "IDLE" });
            }
        }, token);
    }

    private async Task RunDebugSpectrumLoop(double freq, double gain, CancellationToken token)
    {
        await Task.Delay(250, token);

        int sampleRate = 2400000; 
        var binPath = PlatformTools.RtlSdr;
        // Debug spectrum takes an explicit gain (it sweeps to find one), but still needs the
        // configured ppm or the displayed spectrum sits offset from the real frequencies.
        var args = $"-f {freq.ToString(CultureInfo.InvariantCulture)}M -s {sampleRate} {(CurrentTuning() with { GainDb = gain }).CaptureArgs()} -b 1 -";

        _logger.LogInformation($"Debug Spectrum HW: {binPath} {args}");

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
             _logger.LogError(ex, "Failed to start rtl_sdr debug process");
             UpdateState(s => s with { IsHardwareConnected = false });
             return;
        }

        if (process == null) return;

        // Monitor Stderr (the local process: the field may already be cleared or replaced)
        _ = Task.Run(async () => {
            try 
            {
                while (!token.IsCancellationRequested)
                {
                    var line = await process.StandardError.ReadLineAsync(token);
                    if (line == null) break;
                    if (line.Length == 0) continue;
                    _logger.LogInformation($"Debug HW: {line}");
                }
            } 
            catch (OperationCanceledException) { }
            catch (Exception ex) { _logger.LogDebug(ex, "Error monitoring debug stderr"); }
        }, token);

        var bufferSize = 16384 * 4;
        var buffer = new byte[bufferSize];
        var baseStream = process.StandardOutput.BaseStream;
        var lastUpdate = DateTime.MinValue;
        int carried = 0; // keeps I/Q alignment across odd-length pipe reads

        try
        {
            while (!token.IsCancellationRequested)
            {
                var bytesRead = await baseStream.ReadAsync(buffer, carried, buffer.Length - carried, token);
                if (bytesRead <= 0) break;
                int available = carried + bytesRead;
                int iqBytes = available & ~1;

                if ((DateTime.UtcNow - lastUpdate).TotalMilliseconds >= 30)
                {
                    lastUpdate = DateTime.UtcNow;
                    ProcessSamplesForSpectrum(buffer, iqBytes, freq, sampleRate, 1024);
                }
                carried = available - iqBytes;
                if (carried == 1) buffer[0] = buffer[iqBytes];
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            try { process.Kill(true); } catch (Exception ex) { _logger.LogDebug(ex, "Failed to kill debug process"); }
            Interlocked.CompareExchange(ref _scannerProcess, null, process);
            process.Dispose();
        }
    }

    /// <inheritdoc />
    public void AvoidFrequency(double freq, double durationSeconds)
    {
        _channelLockouts[freq] = DateTime.UtcNow.AddSeconds(durationSeconds);
        _logger.LogInformation($"Temporarily avoiding {freq} MHz for {durationSeconds} seconds.");

        // If we are currently on this frequency, resume scan
        if (_state.CurrentFrequency.HasValue && Math.Abs(_state.CurrentFrequency.Value - freq) < 0.001)
        {
            ResumeScan();
        }
    }

    /// <inheritdoc />
    public void ResumeScan()
    {
        _logger.LogInformation("Resume/Skip requested.");

        // Force reset regardless of current state
        _manualOverride = false;
        
        StopDecoding(); // Stops the decoder
        StopScanning(); // Stops the rtl_sdr process and the scanner loop

        _recordingLockoutUntil = DateTime.UtcNow.AddSeconds(3);
        
        // Ensure state is IDLE so StartScanning accepts the request
        UpdateState(s => s with { 
            Status = "IDLE", 
            CurrentFrequency = null, 
            CurrentChannel = null, 
            SignalStrength = 0,
            ManualHoldFrequency = null,
            ParallelChannels = null
        });
        
        // Small delay to let hardware settle before restarting the scan
        StartScanningSoon();
    }

    /// <inheritdoc />
    public void StartDumping(string label)
    {
        var dataDir = AppPaths.SamplesDir;
        if (!Directory.Exists(dataDir)) Directory.CreateDirectory(dataDir);

        // Sanitize the user-supplied label to a safe filename token: this strips path
        // separators and "." so it cannot traverse directories (path injection) and
        // removes control characters/newlines that could forge log entries.
        var safeLabel = System.Text.RegularExpressions.Regex.Replace(label ?? "", "[^A-Za-z0-9_-]", "_");
        if (safeLabel.Length == 0) safeLabel = "dump";

        var fileName = Path.GetFileName($"{safeLabel}_{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}.iq");
        var fullPath = Path.GetFullPath(Path.Combine(dataDir, fileName));

        // Canonicalize and verify the resolved path stays inside the samples directory,
        // so a crafted label can never escape it (path-injection barrier).
        if (!fullPath.StartsWith(dataDir + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidOperationException("Invalid IQ dump path");

        lock (_iqDumpLock)
        {
            CloseIqDump(); // a second start used to leak the first file's handle
            _iqDumpPath = fullPath;
            _iqDumpStream = new FileStream(fullPath, FileMode.Create);
        }
        _logger.LogInformation("Started IQ dumping to {Path}", fullPath);
    }

    /// <inheritdoc />
    public void StopDumping()
    {
        lock (_iqDumpLock) CloseIqDump();
    }

    private void CloseIqDump()
    {
        if (_iqDumpStream == null) return;
        _iqDumpStream.Dispose();
        _iqDumpStream = null;
        _logger.LogInformation("Stopped IQ dumping to {Path}", _iqDumpPath);
        _iqDumpPath = null;
    }

    /// <summary>
    /// Appends raw IQ to the dump, if one is running. Written under the lock, so stopping the
    /// dump mid-write can't throw into the capture loop and restart the capture.
    /// </summary>
    private void DumpIq(byte[] buffer, int offset, int count)
    {
        if (_iqDumpStream == null) return;
        lock (_iqDumpLock)
        {
            try { _iqDumpStream?.Write(buffer, offset, count); }
            catch (IOException ex)
            {
                _logger.LogWarning(ex, "IQ dump write failed; stopping the dump");
                CloseIqDump();
            }
        }
    }

    /// <inheritdoc />
    public byte[][] GetPreRollBuffer()
    {
        // Only the live WebSocket reads this copy. Recording keeps the full buffer.
        if (_lockedAudioFrequency is double frequency && _db.Mutes?.Current.Sdr.Contains(frequency) == true) return [];
        lock (_preRollBuffer)
        {
            return _preRollBuffer.ToArray();
        }
    }

    /// <summary>
    /// Applies <paramref name="change"/> to the current state atomically. State is written from
    /// the SDR loop, decoder stdout/stderr threads and timers at once; an unlocked
    /// <c>_state = _state with {...}</c> let one writer silently undo another's fields.
    /// Listeners get the latest state, so the last notification is never a stale one.
    /// </summary>
    private void UpdateState(Func<ScannerState, ScannerState> change)
    {
        lock (_stateLock) _state = change(_state);
        OnStateChanged?.Invoke(_state);
    }

    /// <summary>
    /// Stamps the current channel context onto a detected signaling event, persists it,
    /// and broadcasts it to clients. Fire-and-forget persistence mirrors the recording path.
    /// </summary>
    private void RaiseRadioEvent(RadioEvent e, Channel? channel = null)
    {
        e.Id = Guid.NewGuid().ToString();
        e.Timestamp = DateTime.UtcNow.ToString("o");
        // Link the event to the recording it coincides with (if any) so the UI can
        // jump to it in the transmission history. A known channel only ever links to its own
        // recording: other channels may be recording at the same time.
        e.TransmissionId ??= channel != null
            ? _recordingService.RecordingIdFor(channel.Frequency)
            : _recordingService.CurrentRecordingId;
        channel = channel?.Configured;
        e.Frequency = channel?.Frequency ?? _state.CurrentChannel?.Frequency ?? _state.CurrentFrequency ?? 0;
        e.AlphaTag = channel?.AlphaTag ?? _state.CurrentChannel?.AlphaTag;

        _db.AddRadioEventAsync(e).ContinueWith(
            t => _logger.LogError(t.Exception, "Failed to persist radio event"),
            TaskContinuationOptions.OnlyOnFaulted);

        OnNewEvent?.Invoke(e);
    }

    /// <summary>
    /// Log an emergency (P25 LCW emergency bit or MDC1200 emergency packet) to the event
    /// log, linked to the transmission it was heard on.
    /// </summary>
    private void RaiseEmergencyEvent(Channel channel, int? unitId, string? transmissionId)
    {
        RaiseRadioEvent(new RadioEvent
        {
            Type = "EMERGENCY",
            Label = unitId.HasValue ? $"Emergency \u2013 Unit {unitId}" : "Emergency",
            UnitId = unitId,
            TransmissionId = transmissionId
        }, channel);
    }

    private void StopScanning()
    {
        _scanCts?.Cancel();
        try { _scannerProcess?.Kill(true); } catch (Exception ex) { _logger.LogDebug(ex, "Failed to kill scanner process"); }
        _scannerProcess = null;

        // Clean up parallel pipelines
        StopParallelPipelines();
    }

    /// <summary>
    /// Disposes pipelines a newer scan has replaced. The mixer and tone state of channels the
    /// new scan also carries belong to it now, so only channels it dropped are closed.
    /// </summary>
    private void DisposeSupersededPipelines(List<ChannelPipeline> pipelines, List<TrunkFollower> trunks)
    {
        foreach (var trunk in trunks) trunk.Dispose();
        var current = _parallelPipelines?.Select(p => p.Channel.Frequency).ToHashSet() ?? new HashSet<double>();
        foreach (var pipeline in pipelines)
        {
            if (!current.Contains(pipeline.Channel.Frequency))
            {
                _mixer.Close(pipeline.Channel.Frequency);
                _toneDetector.ResetStream(pipeline.Channel.Frequency);
            }
            try { pipeline.Dispose(); } catch (Exception ex) { _logger.LogDebug(ex, "Error disposing channel pipeline"); }
        }
    }

    private void StopParallelPipelines()
    {
        if (Interlocked.Exchange(ref _trunks, null) is { } trunks)
            foreach (var trunk in trunks) trunk.Dispose();
        if (_parallelPipelines != null)
        {
            foreach (var pipeline in _parallelPipelines)
            {
                // Close the channel in the shared mixer first so no tick mixes a dead channel,
                // and drop only this channel's tone state: other SDRs are still detecting.
                _mixer.Close(pipeline.Channel.Frequency);
                _toneDetector.ResetStream(pipeline.Channel.Frequency);
                try { pipeline.Dispose(); } catch (Exception ex) { _logger.LogDebug(ex, "Error disposing channel pipeline"); }
            }
            _parallelPipelines = null;
        }

        // Cancel all per-channel activity timeouts
        foreach (var kvp in _parallelActivityTimeouts)
        {
            kvp.Value.Cancel();
        }
        _parallelActivityTimeouts.Clear();
        _parallelLastAudioReset.Clear();
        _parallelLastTones.Clear();
        foreach (var entry in _parallelEncrypted.Values) entry.Timer.Cancel();
        _parallelEncrypted.Clear();
    }

    /// <summary>
    /// Starts the scan once the hardware has settled. Stopping, or another start, in the meantime cancels this one:
    /// two captures would keep each other from opening the dongle.
    /// </summary>
    private void StartScanningSoon()
    {
        var token = NewScan();
        Task.Delay(250, token).ContinueWith(_ => StartScanning(), token, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
    }

    /// <summary>Cancels the current or pending scan, and returns the token of the one that replaces it.</summary>
    private CancellationToken NewScan()
    {
        var scan = new CancellationTokenSource();
        Interlocked.Exchange(ref _scanCts, scan)?.Cancel();
        return scan.Token;
    }

    private void StartScanning()
    {
        // A timer or delayed start that outlived Stop() must not reopen the dongle.
        if (!_running) return;
        var activeChannels = ScanChannels;
        if (activeChannels.Count == 0 || _manualOverride || _state.Status == "RECEIVING") return;

        _channelHits.Clear();
        _scanStartTime = DateTime.UtcNow;
        UpdateState(s => s with { Status = "SCANNING", CurrentFrequency = null, CurrentChannel = null, SignalStrength = 0, ManualHoldFrequency = null, ParallelChannels = null });

        var banks = ScanBanks.Build(activeChannels, _logger);

        var token = NewScan();

        // Use parallel mode for single-bank FastScan with multiple channels
        if (banks.Count == 1 && banks[0].Mode == ScanMode.FastScan && banks[0].Frequencies.Count > 0)
        {
            StartParallelScan(banks[0], activeChannels, token);
        }
        else
        {
            var rate = 2048000;
            Task.Run(() => RunScannerLoop(banks, rate, token), token);
        }
    }

    /// <summary>
    /// Main scanner loop that cycles through scan banks.
    /// If multiple banks exist, each bank runs with a dwell timer before moving to the next.
    /// If only one bank, it runs continuously until the token is cancelled.
    /// </summary>
    private async Task RunScannerLoop(List<ScanBank> banks, int sampleRate, CancellationToken token)
    {
        int bankIndex = 0;
        int failures = 0;

        while (!token.IsCancellationRequested)
        {
            if (banks.Count == 0) break;

            var bank = banks[bankIndex];

            // Broadcast the current scan bank so the frontend shows real-time channel hopping.
            // For multi-channel FastScan banks, don't show the RTL-SDR center frequency — it's
            // not in the user's channel list. Show null so the frontend can indicate "watching N channels".
            var bankDisplayFreq = bank.Frequencies.Count == 1 ? bank.Frequencies[0] : (double?)null;
            var bankDisplayChannel = bank.Frequencies.Count == 1
                ? ScanChannels.FirstOrDefault(c => Math.Abs(c.Frequency - bank.Frequencies[0]) < 0.001)
                : null;
            UpdateState(s => s with { CurrentFrequency = bankDisplayFreq, CurrentChannel = bankDisplayChannel });

            long bytes = 0;
            if (banks.Count > 1)
            {
                // Multiple banks: dwell on each before hopping to the next
                using var dwellCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                dwellCts.CancelAfter(bank.DwellTimeMs);

                try
                {
                    bytes = await RunSingleScanSegment(bank.CenterFrequency, sampleRate, dwellCts.Token, bankDisplayChannel);
                }
                catch (OperationCanceledException)
                {
                    // Expected when dwell time expires or main token cancelled
                }
            }
            else
            {
                // Single bank: run continuously until signal lock or manual stop
                try
                {
                    bytes = await RunSingleScanSegment(bank.CenterFrequency, sampleRate, token, bankDisplayChannel);
                }
                catch (OperationCanceledException) { }
            }

            if (token.IsCancellationRequested) break;

            // No data at all means rtl_sdr couldn't reach the dongle (e.g. it dropped off
            // USB). Back off instead of relaunching it in a tight loop, and keep retrying.
            if (bytes > 0)
            {
                failures = 0;
            }
            else
            {
                failures++;
                var delay = ReconnectDelay(failures);
                _logger.LogWarning($"SDR delivered no data; reconnecting in {delay.TotalSeconds:F0}s (attempt {failures + 1})");
                System.Threading.Interlocked.Increment(ref _restartCount);
                try { await Task.Delay(delay, token); }
                catch (OperationCanceledException) { break; }
            }
            
            bankIndex = (bankIndex + 1) % banks.Count;
        }

        // Loop exited
        if (!token.IsCancellationRequested && _state.Status == "SCANNING")
        {
            UpdateState(s => s with { Status = "IDLE" });
        }
    }
}
