using System.Diagnostics;
using OpenScanner.Server.Interfaces;

namespace OpenScanner.Server.Services;

/// <summary>
/// The whisper model files on this device: downloads the one the user picked, and names an installed
/// one to use while that download runs or fails, so calls keep getting transcripts.
/// Progress and failures go to the <c>TranscriptionModelStatus</c> setting, as
/// <c>ready:model</c>, <c>downloading:model</c>, <c>fallback:model: message</c> (another model is in
/// use) or <c>error:model: message</c> (calls are not being transcribed).
/// </summary>
internal sealed class WhisperModels
{
    internal const string StatusKey = "TranscriptionModelStatus";
    internal const string WorkingModelKey = "TranscriptionWorkingModel";

    /// <summary>Models used as a stand-in when none has worked yet, best first.</summary>
    private static readonly string[] KnownModels =
        ["large-v3-turbo-q5_0", "large-v3-turbo", "medium.en", "small.en", "base.en", "tiny.en"];

    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromHours(1);

    private sealed record Failure(int Count, DateTimeOffset RetryAt, string Reason);

    private readonly IDatabase _db;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly Func<string> _modelsDir;
    private readonly Func<string, string, string?> _download;

    // One download at a time, whichever model it is for.
    private readonly SemaphoreSlim _downloadLock = new(1, 1);

    private readonly object _lock = new();
    // Guarded by _lock.
    private readonly Dictionary<string, Failure> _failures = new();
    private readonly HashSet<string> _background = new();
    private string? _wanted;
    private string? _working;

    /// <param name="download">
    /// Downloads a model (first argument) into an empty folder (second argument) as
    /// <c>ggml-{model}.bin</c>. Returns null, or why it failed. Null uses the real download.
    /// </param>
    public WhisperModels(IDatabase db, ILogger logger, TimeProvider? time = null,
        Func<string>? modelsDir = null, Func<string, string, string?>? download = null)
    {
        _db = db;
        _logger = logger;
        _time = time ?? TimeProvider.System;
        _modelsDir = modelsDir ?? (() => AppPaths.WhisperModelsDir);
        _download = download ?? (AppPaths.IsDesktop ? DownloadOverHttp : DownloadWithScript);
    }

    public string PathOf(string model) => Path.Combine(_modelsDir(), $"ggml-{model}.bin");

    private bool IsInstalled(string model) => File.Exists(PathOf(model));

    /// <summary>
    /// The model to transcribe with now: <paramref name="wanted"/> when it is installed, otherwise
    /// another installed one while <paramref name="wanted"/> downloads in the background. With no
    /// model installed it waits for the download; null when that fails or was tried too recently.
    /// </summary>
    public string? Acquire(string wanted)
    {
        lock (_lock) _wanted = wanted;
        if (IsInstalled(wanted)) return wanted;

        if (FindFallback(wanted) is { } fallback)
        {
            if (!InRetryDelay(wanted, out _)) DownloadInBackground(wanted);
            return fallback;
        }
        return EnsureInstalled(wanted) ? wanted : null;
    }

    /// <summary>Downloads a model the user just picked, in the background, even if it failed a moment ago.</summary>
    public void Prepare(string model)
    {
        lock (_lock)
        {
            _wanted = model;
            _failures.Remove(model);
        }
        if (IsInstalled(model)) SetStatus(model, $"ready:{model}");
        else DownloadInBackground(model);
    }

    /// <summary>Records that whisper ran with this model, which makes it the first choice of stand-in.</summary>
    public void MarkWorking(string model)
    {
        lock (_lock)
        {
            if (_working == model) return;
            _working = model;
        }
        try { _db.SetSettingAsync(WorkingModelKey, model).GetAwaiter().GetResult(); }
        catch (Exception ex) { _logger.LogWarning(ex, "Failed to write {Key}", WorkingModelKey); }
    }

    private string? FindFallback(string wanted)
    {
        string? working;
        lock (_lock) working = _working;
        if (working == null)
        {
            try { working = _db.GetSettingAsync(WorkingModelKey).GetAwaiter().GetResult(); }
            catch (Exception ex) { _logger.LogWarning(ex, "Failed to read {Key}", WorkingModelKey); }
        }
        return KnownModels.Prepend(working)
            .FirstOrDefault(m => m != null && m != wanted && WhisperTranscriptionService.IsValidModelName(m) && IsInstalled(m));
    }

    private bool InRetryDelay(string model, out Failure? failure)
    {
        lock (_lock) return _failures.TryGetValue(model, out failure) && _time.GetUtcNow() < failure.RetryAt;
    }

    private void DownloadInBackground(string model)
    {
        lock (_lock)
        {
            if (!_background.Add(model)) return;
        }
        Task.Run(() =>
        {
            try { EnsureInstalled(model); }
            catch (Exception ex) { _logger.LogWarning(ex, "Preparing model '{Model}' failed", SafeForLog(model)); }
            finally { lock (_lock) _background.Remove(model); }
        });
    }

    private bool EnsureInstalled(string model)
    {
        if (InRetryDelay(model, out _)) return false;
        SetStatus(model, $"downloading:{model}");
        _downloadLock.Wait();
        try
        {
            // Another worker may have downloaded it, or failed to, while this one waited.
            if (IsInstalled(model))
            {
                SetStatus(model, $"ready:{model}");
                return true;
            }
            if (InRetryDelay(model, out var recent))
            {
                SetFailedStatus(model, recent!.Reason);
                return false;
            }
            // The user may have picked another model meanwhile.
            lock (_lock) if (_wanted != model) return false;

            _logger.LogInformation("Downloading Whisper model '{Model}'...", SafeForLog(model));
            var reason = Download(model);
            if (reason == null)
            {
                lock (_lock) _failures.Remove(model);
                _logger.LogInformation("Whisper model '{Model}' downloaded.", SafeForLog(model));
                SetStatus(model, $"ready:{model}");
                return true;
            }

            TimeSpan delay;
            lock (_lock)
            {
                var count = _failures.TryGetValue(model, out var last) ? last.Count + 1 : 1;
                delay = RetryDelay(count);
                _failures[model] = new Failure(count, _time.GetUtcNow() + delay, reason);
            }
            _logger.LogError("Model download for '{Model}' failed: {Reason} Trying again in {Minutes} min.",
                SafeForLog(model), reason, (int)delay.TotalMinutes);
            SetFailedStatus(model, reason);
            return false;
        }
        finally
        {
            _downloadLock.Release();
        }
    }

    /// <summary>1, 2, 4... minutes after each failure in a row, up to an hour.</summary>
    internal static TimeSpan RetryDelay(int failures) =>
        TimeSpan.FromMinutes(Math.Min(Math.Pow(2, failures - 1), MaxRetryDelay.TotalMinutes));

    // Downloads into a folder of its own and moves the finished file into place: a partial file under
    // the final name would pass for an installed model.
    private string? Download(string model)
    {
        var staging = Path.Combine(_modelsDir(), ".download");
        try
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
            Directory.CreateDirectory(staging);
            if (_download(model, staging) is { } reason) return reason;
            var file = Path.Combine(staging, $"ggml-{model}.bin");
            if (!File.Exists(file)) return "the download produced no file.";
            File.Move(file, PathOf(model), overwrite: true);
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error downloading Whisper model '{Model}'", SafeForLog(model));
            return Sentence(ex.GetBaseException().Message);
        }
        finally
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
            catch (Exception ex) { _logger.LogDebug(ex, "Could not delete {Dir}", staging); }
        }
    }

    // whisper.cpp's download-ggml-model.sh.
    private string? DownloadWithScript(string model, string dir)
    {
        var script = AppPaths.WhisperDownloadScript;
        if (!File.Exists(script)) return $"the download script {script} is missing.";

        var psi = new ProcessStartInfo("bash")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = dir
        };
        psi.ArgumentList.Add(script);
        psi.ArgumentList.Add(model);
        psi.ArgumentList.Add(dir);

        // Large models over a slow link can take a while.
        var result = ProcessRunner.Run(psi, 30 * 60 * 1000);
        if (result == null) return "the download could not be started.";
        if (result.TimedOut) return "the download timed out.";
        return result.ExitCode == 0 ? null : DescribeFailure(result.StdErr, result.ExitCode);
    }

    // The desktop app's download: the same file, without needing bash and curl or wget.
    private static string? DownloadOverHttp(string model, string dir)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        using var response = http.Send(
            new HttpRequestMessage(HttpMethod.Get, $"https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-{model}.bin"),
            HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        using var body = response.Content.ReadAsStream();
        using var file = File.Create(Path.Combine(dir, $"ggml-{model}.bin"));
        body.CopyTo(file);
        return response.Content.Headers.ContentLength is { } expected && file.Length != expected
            ? "the download was cut short."
            : null;
    }

    /// <summary>One sentence on why the download script failed, from what it wrote to stderr.</summary>
    internal static string DescribeFailure(string stderr, int exitCode)
    {
        var lines = stderr.Split('\n', '\r').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        // curl retries, so the last error is the one that ended it.
        var error = lines.LastOrDefault(l => l.StartsWith("curl: (", StringComparison.Ordinal));
        if (error != null && error.StartsWith("curl: (60)", StringComparison.Ordinal))
            return "this device could not verify the download server's certificate. Its CA certificates may be damaged or out of date, "
                 + "or something on the network may be intercepting HTTPS (curl error 60).";
        return error != null ? Sentence(error) : $"the download script exited with code {exitCode}.";
    }

    private static string Sentence(string text)
    {
        text = text.ReplaceLineEndings(" ").Trim();
        return text.EndsWith('.') ? text : text + ".";
    }

    private void SetFailedStatus(string model, string reason)
    {
        var fallback = FindFallback(model);
        SetStatus(model, fallback != null
            ? $"fallback:{model}: Could not download {model}: {reason} Using {fallback} until it downloads."
            : $"error:{model}: Could not download {model}: {reason} Calls are not being transcribed.");
    }

    // Only for the model in use: a download that ends after the user picked another says nothing about that one.
    private void SetStatus(string model, string status)
    {
        lock (_lock)
        {
            if (_wanted != model) return;
        }
        try { _db.SetSettingAsync(StatusKey, status).GetAwaiter().GetResult(); }
        catch (Exception ex) { _logger.LogWarning(ex, "Failed to write {Key}", StatusKey); }
    }

    // Model names come from the web app's settings; strip line breaks so they can't forge log entries (CWE-117).
    private static string SafeForLog(string value) => value.Replace("\r", string.Empty).Replace("\n", string.Empty);
}
