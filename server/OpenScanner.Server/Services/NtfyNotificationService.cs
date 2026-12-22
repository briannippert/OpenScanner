using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;

namespace OpenScanner.Server.Services;

/// <summary>
/// Sends a push notification through ntfy (https://ntfy.sh or a self-hosted server)
/// for each fire tone-out, and immediately for each radio emergency. A tone-out push waits for the
/// recording carrying the page to be transcribed and uses the dispatch transcript as its body. When that
/// recording holds only the tones, it waits for the dispatch in the recordings that follow on the
/// frequency. Tone sets heard in one page share a push. If no dispatch arrives
/// (transcription off, or <see cref="DispatchTimeout"/> or <see cref="TranscriptTimeout"/> elapses) it falls
/// back to the channel/frequency/tone details. Configured via the <c>Ntfy*</c> settings:
/// <c>NtfyEnabled</c>, <c>NtfyServerUrl</c> (blank = ntfy.sh), <c>NtfyTopic</c>,
/// <c>NtfyToken</c> (optional bearer token), <c>NtfyPriority</c> (1-5, default 5) and
/// <c>NtfyClickUrl</c> (the address OpenScanner is reached at; when set, tapping a
/// notification opens its call there).
/// </summary>
public class NtfyNotificationService : IHostedService
{
    public const string DefaultServerUrl = "https://ntfy.sh";
    private const int DefaultPriority = 5;

    /// <summary>A repeat page for the same tone set inside this window is not re-sent.</summary>
    public static readonly TimeSpan Cooldown = TimeSpan.FromSeconds(30);

    /// <summary>How long to wait for the page's transcript before sending without it.</summary>
    public static readonly TimeSpan TranscriptTimeout = TimeSpan.FromMinutes(3);

    /// <summary>How long after a tones-only recording ends the dispatch may start.</summary>
    public static readonly TimeSpan DispatchWindow = TimeSpan.FromSeconds(30);

    /// <summary>How long to wait for the dispatch once a tones-only recording is transcribed.</summary>
    public static readonly TimeSpan DispatchTimeout = TimeSpan.FromSeconds(75);

    /// <summary>The pauses before each retry of a push that could not be delivered.</summary>
    public static readonly TimeSpan[] RetryDelays = [TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(6)];

    // A recording and its page start close together. Older recordings are being transcribed again.
    private static readonly TimeSpan MaxPageOffset = TimeSpan.FromMinutes(5);

    // Tones this close can both match one received tone (the detector accepts about 7 Hz either side).
    private const double SameToneHz = 7;

    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    private static readonly JsonSerializerOptions PublishJson = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly IRadioSource _radio;
    private readonly ITranscriptionService _transcription;
    private readonly IDatabase _db;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly TimeProvider _time;
    private readonly ILogger<NtfyNotificationService> _logger;

    private readonly Dictionary<string, DateTimeOffset> _lastSent = new();
    private readonly List<PendingPage> _pending = new();
    // Dispatches transcribed lately, for a page whose own recording finishes transcribing after them.
    private readonly List<CallLog> _recentDispatches = new();
    private readonly object _lock = new();

    /// <summary>A detected tone-out waiting for its recording's transcript.</summary>
    private class PendingPage
    {
        public required RadioEvent Event { get; init; }
        public required DateTimeOffset RaisedAt { get; init; }
        public CancellationTokenSource TimeoutCts { get; } = new();
        /// <summary>The tones-only recording, once transcribed. Null until then.</summary>
        public CallLog? ToneLog { get; set; }
        /// <summary>The latest start of a recording that can hold the dispatch.</summary>
        public DateTimeOffset DispatchBy { get; set; }
        public string? RecordingId => ToneLog?.Id ?? Event.TransmissionId;
    }

    public NtfyNotificationService(IRadioSource radio, ITranscriptionService transcription, IDatabase db, IHttpClientFactory httpClientFactory,
        TimeProvider time, ILogger<NtfyNotificationService> logger)
    {
        _radio = radio;
        _transcription = transcription;
        _db = db;
        _httpClientFactory = httpClientFactory;
        _time = time;
        _logger = logger;
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _radio.OnNewEvent += OnRadioEvent;
        _transcription.OnTranscriptionCompleted += OnTranscriptionCompleted;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        _radio.OnNewEvent -= OnRadioEvent;
        _transcription.OnTranscriptionCompleted -= OnTranscriptionCompleted;
        lock (_lock)
        {
            foreach (var page in _pending) page.TimeoutCts.Cancel();
            _pending.Clear();
            _recentDispatches.Clear();
        }
        return Task.CompletedTask;
    }

    // Raised on the detection/audio thread: never block it on the network.
    private void OnRadioEvent(RadioEvent e) => _ = Task.Run(() => HandleEventAsync(e));

    private void OnTranscriptionCompleted(CallLog log) => _ = Task.Run(() => HandleTranscriptionAsync(log));

    /// <summary>
    /// Queues a notification for <paramref name="e"/> if it is a tone-out, notifications are
    /// enabled, and the tone set isn't inside its cooldown. The push goes out when the
    /// dispatch transcript arrives, or after <see cref="TranscriptTimeout"/>. Never throws.
    /// </summary>
    public async Task HandleEventAsync(RadioEvent e)
    {
        try
        {
            if (e.Type != "TONE_OUT" && e.Type != "EMERGENCY") return;
            if (await LoadConfigAsync() == null) return;

            var now = _time.GetUtcNow();

            // An emergency is pushed straight away: waiting minutes for a transcript
            // defeats the point of the alert.
            if (e.Type == "EMERGENCY")
            {
                var key = $"EMERGENCY|{e.Frequency}|{e.UnitId}";
                lock (_lock)
                {
                    if (_lastSent.TryGetValue(key, out var lastEmergency) && now - lastEmergency < Cooldown) return;
                    _lastSent[key] = now;
                }
                await SendEmergencyAsync(e);
                return;
            }
            var page = new PendingPage { Event = e, RaisedAt = ParseTime(e.Timestamp) ?? now };
            lock (_lock)
            {
                var toneKey = $"TONE_OUT|{e.Frequency}|{e.Label}";
                if (_lastSent.TryGetValue(toneKey, out var last) && now - last < Cooldown) return;
                _lastSent[toneKey] = now;
                _pending.Add(page);
            }

            _ = SendWithoutDispatchAsync(page, TranscriptTimeout);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to queue ntfy notification");
        }
    }

    /// <summary>
    /// Sends the pending pages <paramref name="log"/> holds the dispatch for, as one push. That is
    /// the recording the page was raised during or that was tagged with its tone set or, when that
    /// one held only tones, a later one on the frequency. Never throws.
    /// </summary>
    public async Task HandleTranscriptionAsync(CallLog log)
    {
        try
        {
            var isDispatch = DispatchText.IsDispatch(log.Transcription);
            // Nothing to wait for when no recording will get a transcript.
            var canWait = isDispatch || await _db.GetSettingAsync("EnableTranscription") != "false";
            var now = _time.GetUtcNow();

            List<PendingPage> ready;
            List<PendingPage> waiting = new();
            lock (_lock)
            {
                var own = _pending.Where(p => p.ToneLog == null && IsPageRecording(p, log)).ToList();
                if (isDispatch)
                {
                    _recentDispatches.RemoveAll(d => now - StartOf(d, now) > MaxPageOffset);
                    if (now - StartOf(log, now) <= MaxPageOffset) _recentDispatches.Add(log);
                    ready = own.Concat(_pending.Where(p => IsFollowUp(p, log))).ToList();
                }
                else if (!canWait)
                {
                    ready = own;
                }
                else
                {
                    foreach (var page in own)
                    {
                        page.ToneLog = log;
                        var end = StartOf(log, page.RaisedAt) + TimeSpan.FromSeconds(log.Duration ?? 0);
                        // The duration leaves out silence, so the page itself can be later.
                        page.DispatchBy = (end > page.RaisedAt ? end : page.RaisedAt) + DispatchWindow;
                    }

                    // The dispatch may have been transcribed first.
                    var dispatch = own.Count == 0 ? null : _recentDispatches
                        .Where(d => IsFollowUp(own[0], d))
                        .MinBy(d => StartOf(d, now));
                    ready = dispatch == null ? new() : own;
                    if (dispatch == null) waiting = own;
                    else log = dispatch;
                }
                foreach (var page in ready) _pending.Remove(page);
            }

            foreach (var page in waiting) _ = SendWithoutDispatchAsync(page, DispatchTimeout);
            if (ready.Count > 0) await SendPagesAsync(ready, canWait ? log.Transcription : null, log.Id);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send ntfy notification");
        }
    }

    private static bool SameFrequency(double a, double b) => Math.Abs(a - b) < 0.0000005;

    private static DateTimeOffset? ParseTime(string? timestamp) =>
        DateTimeOffset.TryParse(timestamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t : null;

    private static DateTimeOffset StartOf(CallLog log, DateTimeOffset fallback) => ParseTime(log.Timestamp) ?? fallback;

    /// <summary>Whether the page was heard in this recording.</summary>
    private static bool IsPageRecording(PendingPage page, CallLog log)
    {
        if (page.Event.TransmissionId != null && page.Event.TransmissionId == log.Id) return true;
        return log.DetectedTone != null && log.DetectedTone == page.Event.Label &&
            SameFrequency(page.Event.Frequency, log.Frequency) &&
            (StartOf(log, page.RaisedAt) - page.RaisedAt).Duration() <= MaxPageOffset;
    }

    /// <summary>Whether this recording came soon enough after a tones-only one to be its dispatch.</summary>
    private static bool IsFollowUp(PendingPage page, CallLog log)
    {
        if (page.ToneLog is not { } tones || log.Id == tones.Id) return false;
        if (!SameFrequency(log.Frequency, tones.Frequency)) return false;
        return ParseTime(log.Timestamp) is { } start &&
            start > StartOf(tones, page.RaisedAt) && start <= page.DispatchBy;
    }

    // Safety net: if the dispatch never shows up, send the page with its details instead.
    private async Task SendWithoutDispatchAsync(PendingPage page, TimeSpan timeout)
    {
        try
        {
            await Task.Delay(timeout, _time, page.TimeoutCts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        List<PendingPage> pages;
        lock (_lock)
        {
            if (!_pending.Contains(page)) return;
            // The other tone sets heard in the same recording go in the same push.
            pages = _pending.Where(p => p == page || (p.RecordingId != null && p.RecordingId == page.RecordingId)).ToList();
            foreach (var p in pages) _pending.Remove(p);
        }

        _logger.LogInformation("No dispatch for tone-out {Label} after {Timeout}; sending without it", page.Event.Label, timeout);
        try
        {
            await SendPagesAsync(pages, null, page.RecordingId, page.ToneLog != null ? "No dispatch heard" : null);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send ntfy notification");
        }
    }

    /// <summary>
    /// Leaves out single-tone pages whose tone is part of a two-tone page in the same recording:
    /// they matched one half of that page.
    /// </summary>
    private static List<PendingPage> WithoutPartialMatches(List<PendingPage> pages)
    {
        static bool Same(double? a, double? b) => a is > 0 && b is > 0 && Math.Abs(a.Value - b.Value) <= SameToneHz;
        return pages.Where(single => single.Event.ToneB is > 0 || !pages.Any(pair =>
            pair.Event.ToneB is > 0 && pair.RecordingId == single.RecordingId &&
            (Same(single.Event.ToneA, pair.Event.ToneA) || Same(single.Event.ToneA, pair.Event.ToneB)))).ToList();
    }

    private async Task SendPagesAsync(List<PendingPage> pages, string? transcript, string? callId, string? note = null)
    {
        foreach (var page in pages) page.TimeoutCts.Cancel();

        // Settings may have changed while waiting for the transcript.
        var config = await LoadConfigAsync();
        if (config == null) return;

        pages = WithoutPartialMatches(pages);
        var label = string.Join(", ", pages.Select(p => p.Event.Label).Distinct());
        var body = !string.IsNullOrWhiteSpace(transcript) ? transcript.Trim()
            : string.Join("\n", pages.Select(p => FormatMessage(p.Event)).Distinct().Prepend(note).Where(l => l != null));
        var (ok, message) = await PublishWithRetryAsync(config, $"Tone out: {label}", body, "rotating_light", callId);
        if (!ok) _logger.LogWarning("ntfy notification for {Label} failed: {Message}", label, message);
    }

    private async Task SendEmergencyAsync(RadioEvent e)
    {
        var config = await LoadConfigAsync();
        if (config == null) return;

        var where = string.IsNullOrWhiteSpace(e.AlphaTag) ? e.Label : e.AlphaTag;
        var (ok, message) = await PublishWithRetryAsync(config, $"EMERGENCY: {where}", FormatMessage(e), "sos", e.TransmissionId);
        if (!ok) _logger.LogWarning("ntfy emergency notification for {Label} failed: {Message}", e.Label, message);
    }

    /// <summary>
    /// Sends a sample notification with the saved settings (ignores the enabled switch so it
    /// can be tested before turning on). Returns whether it was accepted and a status message.
    /// </summary>
    public async Task<(bool ok, string message)> SendTestAsync()
    {
        var config = await LoadConfigAsync(requireEnabled: false);
        if (config == null) return (false, "No topic configured");
        var (ok, message, _) = await PublishAsync(config, "OpenScanner test", "ntfy notifications are working.", "white_check_mark");
        return (ok, message);
    }

    internal static string FormatMessage(RadioEvent e)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(e.AlphaTag)) parts.Add(e.AlphaTag!);
        if (e.Frequency > 0) parts.Add($"{e.Frequency.ToString("F4", CultureInfo.InvariantCulture)} MHz");
        if (e.UnitId.HasValue) parts.Add($"Unit {e.UnitId.Value}");
        if (e.ToneA is > 0)
        {
            var tones = $"A {e.ToneA.Value.ToString("0.#", CultureInfo.InvariantCulture)} Hz";
            if (e.ToneB is > 0) tones += $" / B {e.ToneB.Value.ToString("0.#", CultureInfo.InvariantCulture)} Hz";
            parts.Add(tones);
        }
        if (DateTimeOffset.TryParse(e.Timestamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out var ts))
            parts.Add(ts.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture));
        return parts.Count > 0 ? string.Join(" · ", parts) : e.Label;
    }

    private record NtfyConfig(string ServerUrl, string Topic, string? Token, int Priority, string? AppUrl);

    private async Task<NtfyConfig?> LoadConfigAsync(bool requireEnabled = true)
    {
        if (requireEnabled && await _db.GetSettingAsync("NtfyEnabled") != "true") return null;

        var topic = (await _db.GetSettingAsync("NtfyTopic"))?.Trim();
        if (string.IsNullOrEmpty(topic)) return null;

        var server = (await _db.GetSettingAsync("NtfyServerUrl"))?.Trim();
        if (string.IsNullOrEmpty(server)) server = DefaultServerUrl;

        var token = (await _db.GetSettingAsync("NtfyToken"))?.Trim();
        var priority = int.TryParse(await _db.GetSettingAsync("NtfyPriority"), out var p) && p is >= 1 and <= 5
            ? p : DefaultPriority;

        return new NtfyConfig(server.TrimEnd('/'), topic, string.IsNullOrEmpty(token) ? null : token, priority,
            NormalizeAppUrl(await _db.GetSettingAsync("NtfyClickUrl")));
    }

    /// <summary>
    /// The configured OpenScanner address without a trailing slash, assuming http when no scheme
    /// is given. Null when blank or not a usable web address.
    /// </summary>
    internal static string? NormalizeAppUrl(string? value)
    {
        var url = value?.Trim();
        if (string.IsNullOrEmpty(url)) return null;
        if (!url.Contains("://")) url = $"http://{url}";
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme is "http" or "https")
            ? uri.GetLeftPart(UriPartial.Path).TrimEnd('/')
            : null;
    }

    // The client reads ?call= on load (client/src/lib/callLink.ts). Without a call, just open the app.
    private static string? ClickUrl(string? appUrl, string? callId) =>
        appUrl == null ? null
        : string.IsNullOrEmpty(callId) ? $"{appUrl}/"
        : $"{appUrl}/?call={Uri.EscapeDataString(callId)}";

    /// <summary>Publishes, trying again after each of <see cref="RetryDelays"/> if the failure may pass.</summary>
    private async Task<(bool ok, string message)> PublishWithRetryAsync(NtfyConfig config, string title, string message, string tag, string? callId)
    {
        for (int attempt = 0; ; attempt++)
        {
            var (ok, result, transient) = await PublishAsync(config, title, message, tag, callId);
            if (ok || !transient || attempt == RetryDelays.Length) return (ok, result);
            await Task.Delay(RetryDelays[attempt], _time);
        }
    }

    // Uses ntfy's JSON publish API (POST to the server root) rather than headers, so
    // non-ASCII tone set names survive intact.
    private async Task<(bool ok, string message, bool transient)> PublishAsync(NtfyConfig config, string title, string message, string tag, string? callId = null)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, config.ServerUrl)
            {
                Content = JsonContent.Create(new
                {
                    topic = config.Topic,
                    title,
                    message,
                    priority = config.Priority,
                    tags = new[] { tag },
                    click = ClickUrl(config.AppUrl, callId),
                }, options: PublishJson),
            };
            if (config.Token != null)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.Token);

            var client = _httpClientFactory.CreateClient();
            client.Timeout = RequestTimeout;

            using var resp = await client.SendAsync(request);
            if (resp.IsSuccessStatusCode) return (true, $"Sent to {config.Topic}", false);

            var body = await resp.Content.ReadAsStringAsync();
            return (false, $"HTTP {(int)resp.StatusCode}: {body.Trim()}",
                (int)resp.StatusCode >= 500 || resp.StatusCode == HttpStatusCode.TooManyRequests);
        }
        catch (Exception ex)
        {
            return (false, ex.Message, ex is HttpRequestException or TaskCanceledException);
        }
    }
}
