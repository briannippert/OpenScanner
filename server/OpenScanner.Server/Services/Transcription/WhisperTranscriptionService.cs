using System.Globalization;
using System;
using System.IO;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using OpenScanner.Server.Interfaces;
using Microsoft.Extensions.Logging;
using OpenScanner.Server.Devices;
using OpenScanner.Server.Models;

namespace OpenScanner.Server.Services;

public class WhisperTranscriptionService : ITranscriptionService, IDisposable
{
    private readonly IDatabase _db;
    private readonly ILogger<WhisperTranscriptionService> _logger;
    private readonly IConfiguration _config;
    private readonly RemoteTranscriptionClient _remoteClient;
    private readonly ChannelPromptBuilder _channelPrompts;
    private readonly WhisperModels _models;

    private readonly System.Threading.Channels.Channel<(CallLog Log, string AudioPath)> _queueChannel = System.Threading.Channels.Channel.CreateUnbounded<(CallLog Log, string AudioPath)>();
    private readonly List<TranscriptionWorker> _workers = new();
    private readonly object _workersLock = new();
    private readonly CancellationTokenSource _cts = new();

    // Calls being transcribed right now, so the backfill doesn't transcribe the same clip in
    // parallel and overwrite a good transcript with a failed one.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _inProgress = new();

    /// <summary>Marks the temporary 16 kHz files, so ones left by a crash can be found.</summary>
    internal const string TempMarker = ".16k.";

    public event Action<CallLog>? OnTranscriptionCompleted;

    private class TranscriptionWorker
    {
        private readonly CancellationTokenSource _workerCts;
        public Task Task { get; }

        public TranscriptionWorker(Func<CancellationToken, Task> loop, CancellationToken parentToken)
        {
            _workerCts = CancellationTokenSource.CreateLinkedTokenSource(parentToken);
            Task = Task.Run(() => loop(_workerCts.Token));
        }

        public void Stop()
        {
            _workerCts.Cancel();
        }
    }

    public WhisperTranscriptionService(IDatabase db, ILogger<WhisperTranscriptionService> logger, IConfiguration config, RemoteTranscriptionClient remoteClient)
    {
        _db = db;
        _logger = logger;
        _config = config;
        _remoteClient = remoteClient;
        _channelPrompts = new ChannelPromptBuilder(db, logger);
        _models = new WhisperModels(db, logger);

        DeleteStrayTempFiles();

        // Initialize workers based on current setting
        var targetCount = GetTargetThreadCount();
        AdjustWorkers(targetCount);

        // Start background setting monitor
        _ = StartSettingsMonitor(_cts.Token);

        // Proactively ensure the configured model is present (and reflect its
        // status) so the first transmission isn't blocked on a large download.
        // Only meaningful for the local backend — remote uses the server's models.
        if (GetBackend() == "local")
        {
            PrepareModel(GetConfiguredModel());
        }
    }

    // Transcription backend: "local" (whisper-cli on this machine) or "remote"
    // (offloaded to an OpenScanner.WhisperServer over HTTP). Stored in settings.
    private string GetBackend()
    {
        try
        {
            var backend = _db.GetSettingAsync("TranscriptionBackend").GetAwaiter().GetResult();
            if (string.Equals(backend, "remote", StringComparison.OrdinalIgnoreCase)) return "remote";
        }
        catch { /* fall through to local */ }
        return "local";
    }

    private string GetConfiguredModel()
    {
        string? model = null;
        try { model = _db.GetSettingAsync("TranscriptionModel").GetAwaiter().GetResult(); }
        catch { /* fall through to config/default */ }
        if (string.IsNullOrWhiteSpace(model)) model = _config["Transcription:Model"];
        if (string.IsNullOrWhiteSpace(model)) model = "small.en";
        return model;
    }

    public void PrepareModel(string modelName)
    {
        if (IsValidModelName(modelName)) _models.Prepare(modelName);
    }

    /// <summary>How many recordings are transcribed at once, on this device or on each AI server.</summary>
    internal static async Task<int> ReadThreadsAsync(IDatabase db)
    {
        // Each local worker runs whisper with every core, so more workers than cores only
        // adds contention; an unbounded value created workers until memory ran out.
        return int.TryParse(await db.GetSettingAsync("TranscriptionThreads"), out var count)
            ? Math.Clamp(count, 1, Environment.ProcessorCount)
            : Math.Max(1, Environment.ProcessorCount / 2);
    }

    internal int GetTargetThreadCount()
    {
        try
        {
            var threads = ReadThreadsAsync(_db).GetAwaiter().GetResult();
            if (GetBackend() != "remote") return threads;
            // Enough workers to keep every AI server busy.
            return threads * Math.Max(1, _remoteClient.GetServerUrlsAsync().GetAwaiter().GetResult().Count);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to read how many calls to transcribe at once");
            return Math.Max(1, Environment.ProcessorCount / 2);
        }
    }

    private void AdjustWorkers(int targetCount)
    {
        lock (_workersLock)
        {
            if (targetCount < 1) targetCount = 1;

            while (_workers.Count < targetCount)
            {
                var worker = new TranscriptionWorker(WorkerLoop, _cts.Token);
                _workers.Add(worker);
                _logger.LogInformation($"Started transcription worker. Total workers: {_workers.Count}");
            }

            while (_workers.Count > targetCount)
            {
                var lastIdx = _workers.Count - 1;
                var worker = _workers[lastIdx];
                worker.Stop();
                _workers.RemoveAt(lastIdx);
                _logger.LogInformation($"Stopped transcription worker. Total workers: {_workers.Count}");
            }
        }
    }

    private async Task StartSettingsMonitor(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(5000, cancellationToken);
                var targetCount = GetTargetThreadCount();
                AdjustWorkers(targetCount);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in settings monitor loop");
            }
        }
    }

    private async Task WorkerLoop(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                // Wait for work
                var hasWork = await _queueChannel.Reader.WaitToReadAsync(cancellationToken);
                if (!hasWork) break;

                while (_queueChannel.Reader.TryRead(out var job))
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        _queueChannel.Writer.TryWrite(job);
                        break;
                    }

                    await ProcessJobAsync(job, cancellationToken);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal exit
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exception in transcription worker loop");
        }
    }

    private async Task ProcessJobAsync((CallLog Log, string AudioPath) job, CancellationToken cancellationToken)
    {
        _inProgress.TryAdd(job.Log.Id, 0);
        try
        {
            // Run transcription
            var transcription = TranscribeAudio(job.AudioPath, job.Log);

            // Update database
            await _db.UpdateTranscriptionAsync(job.Log.Id, transcription);

            // Update in-memory log object
            job.Log.Transcription = transcription;

            // Notify completion
            OnTranscriptionCompleted?.Invoke(job.Log);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, $"Failed to process transcription for log {job.Log.Id}");
        }
        finally
        {
            _inProgress.TryRemove(job.Log.Id, out _);
        }
    }

    public void QueueTranscription(CallLog log, string audioPath)
    {
        _queueChannel.Writer.TryWrite((log, audioPath));
    }

    public async Task<bool> RetranscribeAsync(CallLog log, string audioPath)
    {
        // Runs on the caller's (backfill) thread — it deliberately does not use the
        // live worker queue, so live transmissions keep priority.
        if (!_inProgress.TryAdd(log.Id, 0))
        {
            _logger.LogDebug("Backfill: call {Id} is already being transcribed", log.Id);
            return true;
        }
        string? transcription;
        try
        {
            transcription = TranscribeAudio(audioPath, log);
        }
        finally
        {
            _inProgress.TryRemove(log.Id, out _);
        }
        await _db.UpdateTranscriptionAsync(log.Id, transcription);
        log.Transcription = transcription;
        OnTranscriptionCompleted?.Invoke(log);
        return !string.IsNullOrWhiteSpace(transcription);
    }

    public TranscriptionQueueStatus GetQueueStatus()
    {
        // Unbounded channels support Count; guard anyway in case that changes.
        var queued = _queueChannel.Reader.CanCount ? _queueChannel.Reader.Count : 0;
        int workers;
        lock (_workersLock) { workers = _workers.Count; }
        return new TranscriptionQueueStatus(queued, workers);
    }

    public void Dispose()
    {
        // Not disposed: running workers still link to its token, and a source without a timer
        // holds nothing that needs releasing.
        _cts.Cancel();

        lock (_workersLock)
        {
            foreach (var worker in _workers)
            {
                worker.Stop();
            }
            _workers.Clear();
        }
    }

    // Default generic radio/dispatch prompt. Biases Whisper toward scanner
    // terminology and style. Overridable via Transcription:Prompt config.
    private const string DefaultPrompt = "Dispatch, Unit 1, 10-4, copy, over. Priority traffic, code 3 response to street intersection. Suspect description: white male, blue jeans. License plate, vehicle registration, bolo. Structure fire, medical emergency, staging area. Status check, affirmative, negative, stand by. Channel 2, tac channel, command post. Kilo, Tango, Zulu, X-ray. 10-20 location, 10-8 in service, 10-7 out of service.";

    // Voice-tuned ffmpeg filter chain applied before handing audio to Whisper:
    // band-limit to the narrowband voice range, denoise, and adaptively normalize
    // loudness (replaces a flat gain that clipped hot clips and under-boosted
    // quiet ones). Overridable via Transcription:AudioFilters config.
    private const string DefaultAudioFilters = "highpass=f=200,lowpass=f=3500,afftdn,dynaudnorm=f=200:g=5,alimiter=limit=0.95";

    // Build the whisper-cli argument string. Kept pure/static so it can be unit
    // tested without a real whisper binary or audio file.
    internal static string BuildWhisperArgs(string modelPath, string wavPath, string prompt, int beamSize, int threads, string? extraArgs)
    {
        // -nt: no timestamps, -otxt: write .txt, -l en: force English.
        // -bs/-bo: beam search (accuracy-first). -t: internal threads.
        // -mc 0: don't carry text context across 30s windows — radio clips are
        //   short/independent, so this removes a common hallucination/repetition
        //   path (equivalent to condition_on_previous_text=false).
        // -et 2.8: entropy threshold that keeps the temperature fallback which
        //   reduces garbage output on hard audio.
        var args = $"-m \"{modelPath}\" -f \"{wavPath}\" -nt -otxt -l en" +
                   $" -bs {beamSize} -bo {beamSize} -t {threads} -mc 0 -et 2.8" +
                   $" --prompt \"{prompt}\"";
        if (!string.IsNullOrWhiteSpace(extraArgs)) args += " " + extraArgs.Trim();
        return args;
    }

    // ggml model names are simple tokens (e.g. "large-v3-turbo-q5_0", "small.en").
    // Validate before using in a path or passing to the download script.
    internal static bool IsValidModelName(string name) =>
        !string.IsNullOrWhiteSpace(name) &&
        System.Text.RegularExpressions.Regex.IsMatch(name, "^[A-Za-z0-9._-]+$");

    // Strips line breaks from a user-influenced value before it is written to a log,
    // preventing forged/injected log entries (CWE-117). Model names come from the
    // web-app settings, so they are treated as untrusted at log sites.
    private static string SafeForLog(string? value) =>
        (value ?? string.Empty).Replace("\r", string.Empty).Replace("\n", string.Empty);

    // Resample an input recording (raw 48k s16le or an encoded file) to 16 kHz mono
    // WAV with the radio voice-filter chain. Shared by the local and remote backends.
    // Returns true when the output file was produced.
    /// <summary>Upper bound for resampling one clip for Whisper.</summary>
    private const int FfmpegConvertTimeoutMs = 120_000;

    private bool ConvertTo16kWav(string audioPath, string tempWavPath)
    {
        var convertStart = new ProcessStartInfo(PlatformTools.Ffmpeg)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        convertStart.ArgumentList.Add("-nostdin");
        convertStart.ArgumentList.Add("-hide_banner");
        convertStart.ArgumentList.Add("-loglevel");
        convertStart.ArgumentList.Add("error");

        if (Path.GetExtension(audioPath).Equals(".raw", StringComparison.OrdinalIgnoreCase))
        {
            convertStart.ArgumentList.Add("-f");
            convertStart.ArgumentList.Add("s16le");
            convertStart.ArgumentList.Add("-ar");
            convertStart.ArgumentList.Add("48000"); // Raw is always 48k now
            convertStart.ArgumentList.Add("-ac");
            convertStart.ArgumentList.Add("1");
        }

        convertStart.ArgumentList.Add("-i");
        convertStart.ArgumentList.Add(audioPath);
        var audioFilters = _config["Transcription:AudioFilters"];
        if (string.IsNullOrWhiteSpace(audioFilters)) audioFilters = DefaultAudioFilters;
        convertStart.ArgumentList.Add("-af");
        convertStart.ArgumentList.Add(audioFilters);
        convertStart.ArgumentList.Add("-ar");
        convertStart.ArgumentList.Add("16000");
        convertStart.ArgumentList.Add("-ac");
        convertStart.ArgumentList.Add("1");
        convertStart.ArgumentList.Add(tempWavPath);
        convertStart.ArgumentList.Add("-y");

        var result = ProcessRunner.Run(convertStart, FfmpegConvertTimeoutMs);
        if (result == null)
        {
            _logger.LogError("FFmpeg could not be started.");
        }
        else if (result.TimedOut)
        {
            _logger.LogError($"FFmpeg conversion timed out. Stderr: {result.StdErr}");
        }
        else if (result.ExitCode != 0)
        {
            _logger.LogError($"FFmpeg conversion failed with exit code {result.ExitCode}. Stderr: {result.StdErr}");
        }

        return File.Exists(tempWavPath);
    }

    public string? TranscribeAudio(string audioPath) => TranscribeAudio(audioPath, null);

    /// <summary>
    /// The prompt sent to the remote server: the user's <c>Transcription:Prompt</c> when set,
    /// otherwise the channel's own prompt (see <see cref="ChannelPromptBuilder"/>), otherwise
    /// <see cref="DefaultPrompt"/> when the call has no channel or it could not be built.
    /// </summary>
    internal string ResolveRemotePrompt(CallLog? log)
    {
        var configured = _config["Transcription:Prompt"];
        if (!string.IsNullOrWhiteSpace(configured)) return configured;
        if (log != null)
        {
            var channel = _channelPrompts.GetPromptAsync(log.AlphaTag, log.Frequency, log.Description).GetAwaiter().GetResult();
            if (!string.IsNullOrWhiteSpace(channel)) return channel;
        }
        return DefaultPrompt;
    }

    /// <summary>
    /// Waits for whisper to finish. False when it timed out, or the service is shutting down:
    /// whisper must not outlive the server by up to the whole timeout.
    /// </summary>
    private bool WaitForWhisper(Process proc, int timeoutMs)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        timeout.CancelAfter(timeoutMs);
        try
        {
            proc.WaitForExitAsync(timeout.Token).GetAwaiter().GetResult();
            return true;
        }
        catch (OperationCanceledException)
        {
            if (_cts.IsCancellationRequested) _logger.LogInformation("Stopping whisper: the server is shutting down");
            else _logger.LogError("Whisper timed out after {Seconds} s", timeoutMs / 1000);
            return false;
        }
    }

    /// <summary>Deletes temporary 16 kHz files a crash or restart left among the recordings.</summary>
    private void DeleteStrayTempFiles()
    {
        try
        {
            var dir = AppPaths.RecordingsDir;
            if (!Directory.Exists(dir)) return;
            foreach (var file in Directory.EnumerateFiles(dir, $"*{TempMarker}*"))
            {
                try { File.Delete(file); }
                catch (Exception ex) { _logger.LogDebug(ex, "Could not delete {File}", file); }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not clean temporary transcription files");
        }
    }

    /// <summary>Whether the recording carried a page. An emergency is flagged in the same field.</summary>
    private static bool IsToneOut(CallLog? log) => log?.DetectedTone is { Length: > 0 } tone && tone != "EMRG";

    /// <summary>When <paramref name="log"/> was heard, from its timestamp (UTC when it has no offset).</summary>
    internal static DateTimeOffset? RecordedAt(CallLog? log) =>
        DateTimeOffset.TryParse(log?.Timestamp, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var heard) ? heard : null;

    /// <summary>
    /// Transcribes one recording. <paramref name="log"/> is the call it belongs to, when known,
    /// so the remote backend can use that channel's prompt.
    /// </summary>
    public string? TranscribeAudio(string audioPath, CallLog? log)
    {
        // Check setting
        var enabled = _db.GetSettingAsync("EnableTranscription").GetAwaiter().GetResult();
        if (enabled != "true") return null;

        var backend = GetBackend();

        // Shared preprocessing target: resample to 16 kHz mono with the radio
        // voice-filter chain (used by both the local and remote backends).
        // Named per run: two runs on one clip used to share the name and delete each other's files.
        var tempWavPath = $"{audioPath}{TempMarker}{Guid.NewGuid():N}.wav";

        // Remote backend: offload to an OpenScanner.WhisperServer over HTTP. We still
        // do the radio-tuned resample locally so the server just transcribes.
        if (backend == "remote")
        {
            try
            {
                if (!ConvertTo16kWav(audioPath, tempWavPath)) return null;
                var remoteModel = _db.GetSettingAsync("RemoteTranscriptionModel").GetAwaiter().GetResult() ?? string.Empty;
                var text = _remoteClient.TranscribeAsync(tempWavPath, remoteModel, ResolveRemotePrompt(log), RecordedAt(log)).GetAwaiter().GetResult();
                if (text == null || !IsToneOut(log)) return text;
                var heardDispatch = DispatchText.IsDispatch(text);
                if (heardDispatch && !DispatchText.EchoesPrompt(text)) return text;

                // After paging tones Whisper can echo the prompt ("Fire radio.") and skip some
                // or all of the dispatch that follows. Without a prompt it usually hears it.
                var unprompted = _remoteClient.TranscribeAsync(tempWavPath, remoteModel, string.Empty, RecordedAt(log)).GetAwaiter().GetResult();
                return DispatchText.IsDispatch(unprompted) && (!heardDispatch || unprompted!.Length > text.Length) ? unprompted : text;
            }
            finally
            {
                if (File.Exists(tempWavPath)) File.Delete(tempWavPath);
            }
        }

        // ---- Local backend (whisper-cli on this machine) ----
        // Model is managed from the web-app settings (DB), falling back to
        // appsettings then a safe default.
        var modelName = GetConfiguredModel();
        if (!IsValidModelName(modelName))
        {
            _logger.LogError("Invalid transcription model name '{Model}'; refusing to use it.", SafeForLog(modelName));
            return null;
        }

        var whisperBin = AppPaths.WhisperCli;

        if (!File.Exists(whisperBin))
        {
            _logger.LogError("Whisper binary not found at {WhisperBin}.", whisperBin);
            return null;
        }

        // Another installed model stands in while the selected one downloads. With none installed
        // this waits for the download: every queued clip needs it, so there is nothing else to do.
        var usedModel = _models.Acquire(modelName);
        if (usedModel == null)
        {
            _logger.LogError("Call not transcribed: model '{Model}' is not available and no other model is installed.", SafeForLog(modelName));
            return null;
        }
        var modelPath = _models.PathOf(usedModel);

        if (!ConvertTo16kWav(audioPath, tempWavPath)) return null;

        // 2. Run Whisper with radio context + accuracy-oriented decode settings.
        var prompt = _config["Transcription:Prompt"];
        if (string.IsNullOrWhiteSpace(prompt)) prompt = DefaultPrompt;
        var beamSize = int.TryParse(_config["Transcription:BeamSize"], out var bs) && bs > 0 ? bs : 5;
        var threads = int.TryParse(_config["Transcription:WhisperThreads"], out var t) && t > 0
            ? t
            : Math.Max(1, Environment.ProcessorCount);
        var extraArgs = _config["Transcription:ExtraArgs"];
        var whisperArgs = BuildWhisperArgs(modelPath, tempWavPath, prompt, beamSize, threads, extraArgs);

        var whisperStart = new ProcessStartInfo(whisperBin, whisperArgs)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(whisperBin)!
        };

        try
        {
            using var proc = Process.Start(whisperStart);
            if (proc != null)
            {
                var stdoutTask = proc.StandardOutput.ReadToEndAsync();
                var stderrTask = proc.StandardError.ReadToEndAsync();

                // A large accuracy-first model on a Pi can be well below real time;
                // allow generous headroom (measured from when whisper starts, not
                // from when the clip was queued). Configurable.
                var timeoutMs = (int)TranscriptionTimeout.LocalAsync(_db, _config).GetAwaiter().GetResult().TotalMilliseconds;
                if (!WaitForWhisper(proc, timeoutMs))
                {
                    proc.Kill(entireProcessTree: true);
                }
                else
                {
                    var stderr = stderrTask.Result;
                    _ = stdoutTask.Result; // holds the transcript, so it is never logged

                    if (proc.ExitCode != 0)
                    {
                        _logger.LogError($"Whisper failed with exit code {proc.ExitCode}.\nStderr: {stderr}");
                    }
                    else
                    {
                        // Log debug info if no file created
                        if (!File.Exists(tempWavPath + ".txt"))
                        {
                            _logger.LogError($"Whisper finished but no output file.\nStderr: {stderr}");
                        }
                        else
                        {
                            _models.MarkWorking(usedModel);
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error running Whisper process");
        }

        File.Delete(tempWavPath); // Clean up WAV

        var txtPath = tempWavPath + ".txt";
        if (File.Exists(txtPath))
        {
            var text = File.ReadAllText(txtPath).Trim();
            File.Delete(txtPath);
            // Whisper sometimes outputs [BLANK_AUDIO] or metadata in brackets
            if (text.StartsWith("[") && text.EndsWith("]")) return null;
            return string.IsNullOrEmpty(text) ? null : text;
        }

        return null;
    }
}