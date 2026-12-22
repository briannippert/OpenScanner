using System.Collections.Concurrent;
using System.Diagnostics;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;

namespace OpenScanner.Server.Services;

public class RecordingService : IRecordingService
{
    /// <summary>Upper bound for converting one recording to MP3.</summary>
    private const int FfmpegConvertTimeoutMs = 120_000;

    private readonly IDatabase _db;
    private readonly ILogger<RecordingService> _logger;
    private readonly ITranscriptionService _transcriptionService;
    private readonly GpsService _gpsService;

    // Legacy single-channel recording state (used by non-parallel mode)
    private readonly object _audioLock = new();
    private FileStream? _recordingStream;
    private string? _currentRecordingPath;
    private long _recordingStartTime;
    private int? _currentSourceID;
    private int? _currentTargetID;
    private readonly List<int> _speakerList = new();

    // Multi-channel recording state (used by parallel mode)
    private readonly ConcurrentDictionary<double, ActiveRecording> _activeRecordings = new();

    // Finalization (ffmpeg MP3 conversion, DB save, transcription queueing) runs here, one
    // recording at a time, never on the caller's thread. Recordings are stopped from the SDR's
    // IQ read loop, and converting there stalled the capture for the length of the ffmpeg run:
    // rtl_sdr overflowed and every other channel lost audio at the end of each call.
    private readonly object _finalizeLock = new();
    private Task _finalizeTail = Task.CompletedTask;

    private long _lastStartTime;

    public event Action<CallLog>? OnNewLog;

    /// <summary>Now, in Unix ms, but never the same twice: a recording's id is its start time, and several can start at once.</summary>
    internal long NextStartTime()
    {
        while (true)
        {
            long last = Interlocked.Read(ref _lastStartTime);
            long next = Math.Max(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), last + 1);
            if (Interlocked.CompareExchange(ref _lastStartTime, next, last) == last) return next;
        }
    }

    /// <inheritdoc />
    public bool IsRecording
    {
        get
        {
            lock (_audioLock) return _recordingStream != null;
        }
    }

    /// <inheritdoc />
    public bool IsChannelRecording(double frequency) => _activeRecordings.ContainsKey(frequency);

    /// <inheritdoc />
    public int ActiveRecordingCount
    {
        get
        {
            var count = _activeRecordings.Count;
            lock (_audioLock)
            {
                if (_recordingStream != null) count++;
            }
            return count;
        }
    }

    /// <inheritdoc />
    public IReadOnlyCollection<string> ActiveRecordingIds
    {
        get
        {
            var ids = _activeRecordings.Values
                .OrderByDescending(r => r.StartTime)
                .Select(r => $"log_{r.StartTime}")
                .ToList();
            lock (_audioLock)
            {
                if (_recordingStream != null) ids.Insert(0, $"log_{_recordingStartTime}");
            }
            return ids;
        }
    }

    /// <inheritdoc />
    public string? RecordingIdFor(double frequency) =>
        _activeRecordings.TryGetValue(frequency, out var rec) ? $"log_{rec.StartTime}" : null;

    /// <inheritdoc />
    public string? CurrentRecordingId
    {
        get
        {
            lock (_audioLock)
            {
                if (_recordingStream != null) return $"log_{_recordingStartTime}";
            }

            if (!_activeRecordings.IsEmpty)
            {
                var latest = _activeRecordings.Values
                    .OrderByDescending(r => r.StartTime)
                    .FirstOrDefault();
                if (latest != null) return $"log_{latest.StartTime}";
            }

            return null;
        }
    }

    public RecordingService(
        IDatabase db, 
        ILogger<RecordingService> logger, 
        ITranscriptionService transcriptionService,
        GpsService gpsService)
    {
        _db = db;
        _logger = logger;
        _transcriptionService = transcriptionService;
        _gpsService = gpsService;

        _transcriptionService.OnTranscriptionCompleted += (log) =>
        {
            if (string.IsNullOrEmpty(log.Transcription)) _logger.LogInformation("No transcript for log {Id}", log.Id);
            else _logger.LogInformation("Transcription completed for log {Id} ({Length} characters)", log.Id, log.Transcription.Length);
            OnNewLog?.Invoke(log);
        };
    }

    public void UpdateSourceTarget(int? src, int? tgt)
    {
        if (src.HasValue) _currentSourceID = src;
        if (tgt.HasValue) _currentTargetID = tgt;
    }

    public void AppendSpeaker(int src)
    {
        if (_speakerList.Count == 0 || _speakerList[^1] != src)
            _speakerList.Add(src);
    }

    public void StartRecording(Channel channel, int? src, int? tgt, LinkedList<byte[]> preRollBuffer)
    {
        var now = NextStartTime();

        var filename = $"rec_{now}_{channel.Frequency}.raw";
        
        // Ensure data dir exists
        var dataDir = AppPaths.RecordingsDir;
        if (!Directory.Exists(dataDir)) Directory.CreateDirectory(dataDir);

        var newPath = Path.Combine(dataDir, filename);
        
        lock (_audioLock)
        {
            if (_recordingStream != null) return;

            _currentRecordingPath = newPath;
            _recordingStartTime = now;
            _currentSourceID = src;
            _currentTargetID = tgt;
            _speakerList.Clear();
            if (src.HasValue) _speakerList.Add(src.Value);

            try 
            {
                _recordingStream = new FileStream(_currentRecordingPath, FileMode.Create);
                _logger.LogInformation($"Starting recording: {filename}");

                // Flush pre-roll buffer
                if (preRollBuffer != null)
                {
                    lock(preRollBuffer) // Safety lock on the collection
                    {
                        foreach (var chunk in preRollBuffer)
                        {
                            _recordingStream.Write(chunk, 0, chunk.Length);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to create recording file");
            }
        }
    }

    public void ProcessAudio(byte[] audio)
    {
        lock (_audioLock)
        {
            if (_recordingStream != null && _recordingStream.CanWrite)
            {
                try
                {
                    _recordingStream.Write(audio, 0, audio.Length);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error writing to recording stream");
                }
            }
        }
    }

    public void StopRecording(Channel channel, string? lastDetectedTone)
    {
        string? recordingPath;
        long startTime;
        string? speakerChain;
        int? sourceID;
        int? targetID;

        lock (_audioLock)
        {
            if (_recordingStream == null) return;
            _recordingStream.Close();
            _recordingStream = null;
            recordingPath = _currentRecordingPath;
            startTime = _recordingStartTime;
            sourceID = _currentSourceID;
            targetID = _currentTargetID;
            speakerChain = _speakerList.Count > 1
                ? string.Join(" → ", _speakerList)
                : null;
            _currentRecordingPath = null;
        }

        // Shared convert (RAW -> MP3), save, and transcribe logic.
        QueueFinalize(recordingPath, startTime, channel, sourceID, targetID,
                      lastDetectedTone, speakerChain);
    }

    // --- Multi-channel (parallel mode) methods ---

    /// <inheritdoc />
    public void UpdateSourceTarget(double frequency, int? src, int? tgt)
    {
        if (_activeRecordings.TryGetValue(frequency, out var rec))
        {
            lock (rec.Lock)
            {
                if (src.HasValue) rec.SourceID = src;
                if (tgt.HasValue) rec.TargetID = tgt;
            }
        }
    }

    /// <inheritdoc />
    public void AppendSpeaker(double frequency, int src)
    {
        if (_activeRecordings.TryGetValue(frequency, out var rec))
        {
            lock (rec.Lock)
            {
                if (rec.SpeakerList.Count == 0 || rec.SpeakerList[^1] != src)
                    rec.SpeakerList.Add(src);
            }
        }
    }

    /// <inheritdoc />
    public void ProcessAudio(double frequency, byte[] audio)
    {
        if (_activeRecordings.TryGetValue(frequency, out var rec))
        {
            lock (rec.Lock)
            {
                if (rec.Stream != null && rec.Stream.CanWrite)
                {
                    try
                    {
                        rec.Stream.Write(audio, 0, audio.Length);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, $"Error writing to recording stream for {frequency} MHz");
                    }
                }
            }
        }
        else
        {
            // Fallback: route to legacy single-channel recording
            ProcessAudio(audio);
        }
    }

    /// <summary>
    /// Start a multi-channel recording for the given channel (parallel mode).
    /// Uses the ConcurrentDictionary-based storage keyed by frequency.
    /// </summary>
    public void StartParallelRecording(Channel channel, int? src, int? tgt, LinkedList<byte[]>? preRollBuffer)
    {
        var now = NextStartTime();
        var filename = $"rec_{now}_{channel.Frequency}.raw";
        var dataDir = AppPaths.RecordingsDir;
        if (!Directory.Exists(dataDir)) Directory.CreateDirectory(dataDir);
        var path = Path.Combine(dataDir, filename);

        var rec = new ActiveRecording
        {
            Path = path,
            StartTime = now,
            SourceID = src,
            TargetID = tgt,
            Channel = channel
        };
        if (src.HasValue) rec.SpeakerList.Add(src.Value);

        // Held while the file is created: a stop on another thread (the stderr reader seeing an
        // encrypted call, say) can find the recording as soon as it is added, and must wait for
        // the stream it is about to close. Unlocked, it closed a null stream and the file
        // created afterwards was never closed or finalized.
        lock (rec.Lock)
        {
            if (!_activeRecordings.TryAdd(channel.Frequency, rec))
            {
                _logger.LogWarning($"Recording already active for {channel.Frequency} MHz, skipping");
                return;
            }

            try
            {
                rec.Stream = new FileStream(path, FileMode.Create);
                _logger.LogInformation($"Started parallel recording: {filename}");

                if (preRollBuffer != null)
                {
                    lock (preRollBuffer)
                    {
                        foreach (var chunk in preRollBuffer)
                            rec.Stream.Write(chunk, 0, chunk.Length);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Failed to create recording file for {channel.Frequency} MHz");
                rec.Stream?.Dispose();
                rec.Stream = null;
                _activeRecordings.TryRemove(new(channel.Frequency, rec));
            }
        }
    }

    /// <summary>
    /// Stop a multi-channel recording and finalize (convert, transcribe, save to DB).
    /// </summary>
    public void StopParallelRecording(double frequency, string? lastDetectedTone)
    {
        if (!_activeRecordings.TryRemove(frequency, out var rec))
            return;

        string? recordingPath;
        long startTime;
        string? speakerChain;
        Channel channel;

        lock (rec.Lock)
        {
            rec.Stream?.Close();
            rec.Stream = null;
            recordingPath = rec.Path;
            startTime = rec.StartTime;
            channel = rec.Channel;
            speakerChain = rec.SpeakerList.Count > 1
                ? string.Join(" \u2192 ", rec.SpeakerList)
                : null;
        }

        QueueFinalize(recordingPath, startTime, channel, rec.SourceID, rec.TargetID,
                      lastDetectedTone, speakerChain);
    }

    /// <summary>Recordings younger than this when a call proves to be encrypted are deleted.</summary>
    private const int EncryptedDiscardMs = 2000;

    /// <inheritdoc />
    public void StopEncryptedRecording(double frequency, string? lastDetectedTone)
    {
        if (!_activeRecordings.TryGetValue(frequency, out var rec)) return;
        if (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - rec.StartTime >= EncryptedDiscardMs)
        {
            StopParallelRecording(frequency, lastDetectedTone);
            return;
        }

        if (!_activeRecordings.TryRemove(new(frequency, rec))) return;
        lock (rec.Lock)
        {
            rec.Stream?.Close();
            rec.Stream = null;
            try { if (rec.Path != null) File.Delete(rec.Path); }
            catch (Exception ex) { _logger.LogDebug(ex, "Failed to delete the recording of an encrypted call"); }
        }
        _logger.LogInformation("Discarded the recording on {Channel}: the call is encrypted.", rec.Channel.AlphaTag);
    }

    /// <summary>
    /// Recordings shorter than this (0.4 s of 48 kHz s16le) are dropped: a squelch blip, not a call.
    /// It used to be 4 KB, about 43 ms.
    /// </summary>
    internal const int MinRecordingBytes = 96000 * 4 / 10;

    private static bool IsAnalog(Channel channel) =>
        channel.Mode?.ToUpperInvariant() is "NFM" or "FM" or "AM" or "WFM";

    private bool LooksLikeStatic(string rawPath)
    {
        try
        {
            return RecordingQuality.LooksLikeStaticOnly(File.ReadAllBytes(rawPath));
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not check {Path} for static; keeping it", rawPath);
            return false;
        }
    }

    /// <summary>
    /// Completes once every recording stopped so far has been finalized. For tests and shutdown.
    /// </summary>
    internal Task WhenFinalized()
    {
        lock (_finalizeLock) return _finalizeTail;
    }

    /// <summary>
    /// Queues a stopped recording for finalization behind any already waiting. The elapsed
    /// time is measured now, at stop, so a backlog doesn't stretch it.
    /// </summary>
    private void QueueFinalize(string? recordingPath, long startTime, Channel channel,
                               int? sourceID, int? targetID,
                               string? lastDetectedTone, string? speakerChain)
    {
        long stoppedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        lock (_finalizeLock)
        {
            _finalizeTail = _finalizeTail.ContinueWith(_ =>
            {
                try
                {
                    FinalizeRecording(recordingPath, startTime, stoppedAt, channel, sourceID, targetID,
                                      lastDetectedTone, speakerChain);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to finalize recording {Path}", recordingPath);
                }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }

    /// <summary>
    /// Shared finalization logic: convert RAW to WAV, transcribe, save to DB.
    /// </summary>
    private void FinalizeRecording(string? recordingPath, long startTime, long stoppedAt, Channel channel,
                                    int? sourceID, int? targetID,
                                    string? lastDetectedTone, string? speakerChain)
    {
        // A followed call is recorded by its own frequency, and saved under its trunked system.
        channel = channel.Configured;

        // Wall-clock elapsed is used only as a coarse liveness gate. The stored
        // duration is derived from the audio actually written (below) so it
        // matches the playable clip, since wall-clock over-counts the silent
        // finalize hang time (2s, or up to 10s after a tone-out) and under-counts
        // the pre-roll buffer prepended at the start.
        var elapsed = (stoppedAt - startTime) / 1000.0;
        _logger.LogInformation($"Recording elapsed: {elapsed:F1}s. Raw file exists: {File.Exists(recordingPath)}");

        if (elapsed >= 0.5 && recordingPath != null && File.Exists(recordingPath) && channel != null)
        {
            var fileInfo = new FileInfo(recordingPath);
            if (fileInfo.Length < MinRecordingBytes)
            {
                try { File.Delete(recordingPath); } catch (Exception ex) { _logger.LogDebug(ex, "Failed to delete small recording file"); }
                _logger.LogInformation($"Deleted short recording ({fileInfo.Length} bytes, under {MinRecordingBytes}).");
                return;
            }

            // Analog squelch can still open on interference. A clip that is nothing but steady
            // noise isn't a call: drop it rather than list it and have Whisper invent words.
            // Tone-outs are steady by nature and always kept.
            if (lastDetectedTone == null && IsAnalog(channel) && LooksLikeStatic(recordingPath))
            {
                try { File.Delete(recordingPath); } catch (Exception ex) { _logger.LogDebug(ex, "Failed to delete static recording file"); }
                _logger.LogInformation($"Deleted static-only recording on {channel.AlphaTag} ({fileInfo.Length / 96000.0:F1}s).");
                return;
            }

            // Raw audio is 48 kHz mono 16-bit PCM = 96000 bytes/sec. Deriving the
            // duration from the byte count matches the actual MP3 length.
            const double RawBytesPerSecond = 48000.0 * 2.0;
            var duration = fileInfo.Length / RawBytesPerSecond;

            // Convert RAW to compressed MP3 (mono, 32 kbps, 16 kHz) to save disk space. The audio
            // is voice band (analog is filtered to 3.4 kHz, digital vocoders stop at 4 kHz), so
            // 16 kHz loses nothing, and at 32 kbps it sounds far better than spending the same
            // bits on a 48 kHz stream.
            var mp3Path = Path.ChangeExtension(recordingPath, ".mp3");
            try
            {
                var convertStart = new ProcessStartInfo(PlatformTools.Ffmpeg)
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                // Keep stderr to real problems (the default banner and stats are not errors).
                convertStart.ArgumentList.Add("-nostdin");
                convertStart.ArgumentList.Add("-hide_banner");
                convertStart.ArgumentList.Add("-loglevel"); convertStart.ArgumentList.Add("error");
                // Input: raw 48k mono s16le
                convertStart.ArgumentList.Add("-f"); convertStart.ArgumentList.Add("s16le");
                convertStart.ArgumentList.Add("-ar"); convertStart.ArgumentList.Add("48000");
                convertStart.ArgumentList.Add("-ac"); convertStart.ArgumentList.Add("1");
                convertStart.ArgumentList.Add("-i"); convertStart.ArgumentList.Add(recordingPath);
                // Output: MP3, mono, 32 kbps
                convertStart.ArgumentList.Add("-codec:a"); convertStart.ArgumentList.Add("libmp3lame");
                convertStart.ArgumentList.Add("-b:a"); convertStart.ArgumentList.Add("32k");
                convertStart.ArgumentList.Add("-ar"); convertStart.ArgumentList.Add("16000");
                convertStart.ArgumentList.Add("-ac"); convertStart.ArgumentList.Add("1");
                convertStart.ArgumentList.Add(mp3Path);
                convertStart.ArgumentList.Add("-y");

                // Both streams are drained concurrently and the call is bounded, so a chatty or
                // wedged ffmpeg can't freeze the recording thread.
                var result = ProcessRunner.Run(convertStart, FfmpegConvertTimeoutMs);
                if (result == null)
                    _logger.LogError("FFmpeg could not be started.");
                else
                {
                    if (result.TimedOut) _logger.LogError($"FFmpeg timed out converting {recordingPath}.");
                    if (!string.IsNullOrWhiteSpace(result.StdOut)) _logger.LogInformation($"FFmpeg Output: {result.StdOut}");
                    if (!string.IsNullOrWhiteSpace(result.StdErr)) _logger.LogError($"FFmpeg Error: {result.StdErr}");
                }

                if (File.Exists(mp3Path))
                {
                    _logger.LogInformation($"MP3 file created successfully: {mp3Path}");
                    try { File.Delete(recordingPath); } catch (Exception ex) { _logger.LogDebug(ex, "Failed to delete original RAW file after conversion"); }
                    recordingPath = mp3Path;
                }
                else
                {
                    _logger.LogError($"MP3 file was not created by FFmpeg at {mp3Path}.");
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "MP3 conversion failed");
            }

            var gps = _gpsService.GetLastLocation();
            var lat = gps?.Lat ?? 0;
            var lon = gps?.Lon ?? 0;

            var log = new CallLog(
                 $"log_{startTime}",
                 DateTimeOffset.FromUnixTimeMilliseconds(startTime).UtcDateTime.ToString("o"),
                 channel.Frequency,
                 channel.AlphaTag,
                 channel.Description,
                 lat != 0 ? lat : null,
                 lon != 0 ? lon : null,
                 Path.GetFileName(recordingPath),
                 duration,
                 null, // transcription starts as null and is populated asynchronously
                 sourceID,
                 targetID,
                 lastDetectedTone,
                 speakerChain
             );

            _logger.LogInformation($"Recording path before saving: {recordingPath}, exists: {File.Exists(recordingPath)}");
            _db.SaveTransmissionAsync(log).ContinueWith(t => {
                if (t.IsFaulted) _logger.LogError(t.Exception, "Failed to save transmission");
            });

            _logger.LogInformation($"Saved transmission: {duration:F1}s | RID: {sourceID} | Tone: {lastDetectedTone} | Text: (queued)");
            _logger.LogInformation($"Recording saved to: {recordingPath}");
            OnNewLog?.Invoke(log);

            // Queue transcription in the background
            _transcriptionService.QueueTranscription(log, recordingPath);
        }
        else if (recordingPath != null)
        {
            try { File.Delete(recordingPath); } catch (Exception ex) { _logger.LogDebug(ex, "Failed to delete aborted recording file"); }
        }
    }
}

/// <summary>
/// State for a single active recording in parallel mode.
/// </summary>
internal class ActiveRecording
{
    public readonly object Lock = new();
    public FileStream? Stream;
    public string Path = string.Empty;
    public long StartTime;
    public int? SourceID;
    public int? TargetID;
    public Channel Channel = new();
    public readonly List<int> SpeakerList = new();
}