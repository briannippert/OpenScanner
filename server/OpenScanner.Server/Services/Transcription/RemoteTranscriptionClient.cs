using System.Globalization;
using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;

namespace OpenScanner.Server.Services;

/// <summary>A model advertised by a remote OpenScanner.WhisperServer.</summary>
public record RemoteModel(string Id, string Label);

/// <summary>
/// One call in a <c>/v2/transmission</c> request: the call being analyzed, or an earlier call
/// on the same channel sent as history (which also carries <see cref="Id"/> and any stored
/// <see cref="CallType"/>/<see cref="Summary"/>).
/// </summary>
public sealed record TransmissionV2Call
{
    public string? Id { get; init; }
    public string Text { get; init; } = string.Empty;
    /// <summary>ISO 8601; normalized to round-trip UTC when sent.</summary>
    public string? Timestamp { get; init; }
    public int? SourceId { get; init; }
    public string? SourceAlias { get; init; }
    public int? TalkgroupId { get; init; }
    public string? TalkgroupAlias { get; init; }
    public string? SpeakerChain { get; init; }
    public string? CallType { get; init; }
    public string? Summary { get; init; }
    /// <summary>The radios heard in the call, in key-up order, with their aliases and console flags.</summary>
    public IReadOnlyList<TransmissionV2Speaker>? Speakers { get; init; }
    /// <summary>
    /// A history call in which a unit of the current call was heard. Not sent; when history is
    /// trimmed to the server's limits these calls are kept over other traffic.
    /// </summary>
    public bool SharesUnit { get; init; }
    /// <summary>History only: the incident the call was grouped into, and what its analysis found.</summary>
    public string? IncidentId { get; init; }
    public string? IncidentStatus { get; init; }
    public string? Address { get; init; }
}

/// <summary>One radio heard in a <c>/v2/transmission</c> call. <see cref="Console"/> null means unknown.</summary>
public sealed record TransmissionV2Speaker(int Id, string? Alias, bool? Console);

/// <summary>
/// One call of an incident in a <c>/v2/incident/summary</c> request, with what its own
/// <c>/v2/transmission</c> analysis returned.
/// </summary>
public sealed record IncidentSummaryCall
{
    public string Id { get; init; } = string.Empty;
    public string Text { get; init; } = string.Empty;
    /// <summary>ISO 8601; normalized to round-trip UTC when sent.</summary>
    public string? Timestamp { get; init; }
    public int? SourceId { get; init; }
    public string? SourceAlias { get; init; }
    public int? TalkgroupId { get; init; }
    public string? TalkgroupAlias { get; init; }
    public string? CallType { get; init; }
    public string? Summary { get; init; }
    public string? IncidentStatus { get; init; }
    public string? Address { get; init; }
    /// <summary>The geocoder's address, which spells a misheard street right.</summary>
    public string? MatchedAddress { get; init; }
}

/// <summary>
/// Talks to a remote <c>OpenScanner.WhisperServer</c> over HTTP so transcription can be
/// offloaded from the Pi. The base URL is read from the <c>RemoteTranscriptionUrl</c> setting
/// for the live transcribe path; the model/health probes take an explicit URL so the settings
/// UI can test a server before the value is saved.
/// </summary>
public class RemoteTranscriptionClient
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IDatabase _db;
    private readonly IConfiguration _config;
    private readonly ILogger<RemoteTranscriptionClient> _logger;
    private readonly AiServerPool _pool;

    public RemoteTranscriptionClient(IHttpClientFactory httpClientFactory, IDatabase db, IConfiguration config, ILogger<RemoteTranscriptionClient> logger)
    {
        _httpClientFactory = httpClientFactory;
        _db = db;
        _config = config;
        _logger = logger;
        _pool = new AiServerPool(db);
    }

    private Task<TimeSpan> GetTimeoutAsync() => TranscriptionTimeout.RemoteAsync(_db, _config);

    private static string Normalize(string url) => url.TrimEnd('/');

    /// <summary>
    /// True for an absolute http(s) URL: the only kind a remote server may be given as. A bare
    /// check for "absolute" is not enough: on Linux a path such as <c>/srv/x</c> parses as an
    /// absolute <c>file://</c> URI.
    /// </summary>
    public static bool IsHttpUrl([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    /// <summary>Strips line breaks so a user-supplied URL cannot forge extra log entries.</summary>
    private static string SafeForLog(string? value) =>
        (value ?? string.Empty).Replace("\r", string.Empty).Replace("\n", string.Empty);

    /// <summary>The configured remote server base URL, or null when not set.</summary>
    public async Task<string?> GetConfiguredUrlAsync()
    {
        var url = await _db.GetSettingAsync("RemoteTranscriptionUrl");
        return string.IsNullOrWhiteSpace(url) ? null : Normalize(url);
    }

    /// <summary>Every configured server, the main one first.</summary>
    public Task<IReadOnlyList<string>> GetServerUrlsAsync() => _pool.GetUrlsAsync();

    /// <summary>The first configured server that <paramref name="supports"/> something, or null.</summary>
    public async Task<string?> FindServerAsync(Func<string, CancellationToken, Task<bool>> supports, CancellationToken ct = default)
    {
        foreach (var url in await _pool.GetUrlsAsync())
        {
            if (await supports(url, ct)) return url;
        }
        return null;
    }

    /// <summary>Whether the server analyzes calls, with or without history.</summary>
    public async Task<bool> CanAnalyzeAsync(string url, CancellationToken ct = default) =>
        await ProbeTransmissionRoutesAsync(url, ct) is { V1: true } or { V2: true };

    /// <summary>
    /// Waits for a server to analyze or summarize on, leaving out those in <paramref name="tried"/>.
    /// Each does one at a time, as its LLM would only queue more. Null when no server is left.
    /// </summary>
    public Task<AiServerPool.Lease?> AcquireAnalysisAsync(Func<string, CancellationToken, Task<bool>> supports,
        IReadOnlySet<string> tried, CancellationToken ct = default) =>
        _pool.AcquireAsync(AiWork.Analysis, 1, url => supports(url, ct), tried, ct);

    // A 4xx is about the request, so the server is not rested for it.
    private void ReportStatus(AiWork work, string url, System.Net.HttpStatusCode code)
    {
        if ((int)code >= 500) _pool.ReportFailure(work, url);
    }

    /// <summary>
    /// Send a (16 kHz mono) WAV to an AI server and return the transcript: the main one when it has a
    /// free slot, otherwise an extra one. When a server fails, the others are tried.
    /// Returns null on any failure or empty/blank result so the caller can fall through.
    /// <paramref name="recordedAt"/> is when the call was heard: the server writes a spoken time
    /// ("your timeout is 1030") as a clock time only when it is close to it, and otherwise
    /// compares it with the time it receives the audio, which is wrong when transcription is behind.
    /// </summary>
    public async Task<string?> TranscribeAsync(string wavPath, string model, string prompt, DateTimeOffset? recordedAt = null, CancellationToken ct = default)
    {
        var slots = await WhisperTranscriptionService.ReadThreadsAsync(_db);
        var tried = new HashSet<string>();
        while (await _pool.AcquireAsync(AiWork.Transcription, slots, null, tried, ct) is { } lease)
        {
            using (lease)
            {
                tried.Add(lease.Url);
                var (answered, text) = await TranscribeOnAsync(lease.Url, wavPath, model, prompt, recordedAt, ct);
                if (answered) return text;
            }
            ct.ThrowIfCancellationRequested();
        }
        if (tried.Count == 0) _logger.LogError("Remote transcription selected but no valid AI server URL is set.");
        return null;
    }

    /// <summary>Transcribes on one server. Not answered means it failed; an answer without speech has no text.</summary>
    private async Task<(bool Answered, string? Text)> TranscribeOnAsync(string baseUrl, string wavPath, string model, string prompt, DateTimeOffset? recordedAt, CancellationToken ct)
    {
        try
        {
            using var content = new MultipartFormDataContent();
            await using var fs = File.OpenRead(wavPath);
            var fileContent = new StreamContent(fs);
            fileContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("audio/wav");
            content.Add(fileContent, "file", Path.GetFileName(wavPath));
            if (!string.IsNullOrWhiteSpace(model)) content.Add(new StringContent(model), "model");
            if (!string.IsNullOrEmpty(prompt)) content.Add(new StringContent(prompt), "prompt");
            if (recordedAt is { } heard)
                content.Add(new StringContent(heard.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)), "recordedAt");

            var client = _httpClientFactory.CreateClient();
            client.Timeout = await GetTimeoutAsync();

            using var resp = await client.PostAsync($"{baseUrl}/transcribe", content, ct);
            if (!resp.IsSuccessStatusCode)
            {
                var body = await resp.Content.ReadAsStringAsync(ct);
                _logger.LogError("Remote transcription failed (HTTP {Code}): {Body}", (int)resp.StatusCode, body);
                ReportStatus(AiWork.Transcription, baseUrl, resp.StatusCode);
                return (false, null);
            }

            var json = await resp.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            var text = json.TryGetProperty("text", out var t) ? t.GetString()?.Trim() : null;
            if (string.IsNullOrEmpty(text)) return (true, null);
            if (text.StartsWith('[') && text.EndsWith(']')) return (true, null);
            return (true, text);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error calling remote transcription server at {Url}", SafeForLog(baseUrl));
            if (!ct.IsCancellationRequested) _pool.ReportFailure(AiWork.Transcription, baseUrl);
            return (false, null);
        }
    }

    /// <summary>Query the models installed on a remote server (used to populate the UI dropdown).</summary>
    public async Task<IReadOnlyList<RemoteModel>> GetModelsAsync(string url, CancellationToken ct = default)
    {
        var baseUrl = Normalize(url);
        var client = _httpClientFactory.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(15);

        using var resp = await client.GetAsync($"{baseUrl}/models", ct);
        resp.EnsureSuccessStatusCode();
        var json = await resp.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);

        var models = new List<RemoteModel>();
        if (json.TryGetProperty("models", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var m in arr.EnumerateArray())
            {
                var id = m.TryGetProperty("id", out var idProp) ? idProp.GetString() : null;
                if (string.IsNullOrWhiteSpace(id)) continue;
                var label = m.TryGetProperty("label", out var lblProp) ? lblProp.GetString() : null;
                models.Add(new RemoteModel(id!, string.IsNullOrWhiteSpace(label) ? id! : label!));
            }
        }
        return models;
    }

    /// <summary>Probe a remote server's /health endpoint. Returns the raw JSON for the "Test" button.</summary>
    public async Task<JsonElement?> HealthAsync(string url, CancellationToken ct = default)
    {
        var baseUrl = Normalize(url);
        var client = _httpClientFactory.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(15);
        try
        {
            using var resp = await client.GetAsync($"{baseUrl}/health", ct);
            var json = await resp.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            return json;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Health probe failed for {Url}", SafeForLog(baseUrl));
            return null;
        }
    }

    // ---- AI call analysis (/transmission) ----

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>The server accepts at most this many characters of text.</summary>
    public const int MaxTransmissionTextLength = 2000;

    /// <summary>
    /// <c>/v2/transmission</c> history limits of a server that does not report its own (in
    /// <c>/health</c>); breaking one gets a 400, so requests are trimmed to fit.
    /// </summary>
    public const int MaxHistoryItems = 10;
    public const int MaxHistoryTextLength = 6000;
    /// <summary>The setting for how many history calls to send, at most the server's limit.</summary>
    public const string HistoryCallsSetting = "AiHistoryCalls";
    public const int MaxHistoryCallsSetting = 50;

    /// <summary>How many history calls, and how much of their text in all, a request carries.</summary>
    public readonly record struct HistoryLimits(int Calls, int Characters)
    {
        public static readonly HistoryLimits Default = new(MaxHistoryItems, MaxHistoryTextLength);
    }
    public const int MaxShortFieldLength = 100;
    public const int MaxSummaryLength = 500;
    public const int MaxSpeakers = 32;

    /// <summary><c>/v2/incident/summary</c> limits; breaking one gets a 400, so requests are trimmed to fit.</summary>
    public const int MaxIncidentCalls = 20;
    /// <summary>How many of an incident's first calls are kept when it has more calls than fit.</summary>
    public const int FirstIncidentCalls = 2;
    public const int MaxIncidentTextLength = 8000;
    public const int MaxAddressLength = 200;

    private static readonly TimeSpan CapabilityCacheTtl = TimeSpan.FromMinutes(5);
    private readonly ConcurrentDictionary<string, (Capabilities Caps, DateTime CheckedUtc)> _capabilityCache = new();

    private readonly record struct Capabilities(bool V1, bool V2, bool IncidentSummary, bool UnitStatus, HistoryLimits History);

    /// <summary>
    /// Whether the server at <paramref name="url"/> offers AI call analysis, detected by
    /// a <c>POST /transmission</c> operation in its OpenAPI document
    /// (<c>/swagger/v1/swagger.json</c>). Cached per URL for a few minutes; any failure
    /// counts as unsupported.
    /// </summary>
    public async Task<bool> HasTransmissionRouteAsync(string url, CancellationToken ct = default) =>
        (await ProbeTransmissionRoutesAsync(url, ct)).V1;

    /// <summary>
    /// Whether the server at <paramref name="url"/> offers <c>POST /v2/transmission</c>
    /// (analysis with call history). Same probe and cache as <see cref="HasTransmissionRouteAsync"/>.
    /// </summary>
    public async Task<bool> HasTransmissionV2RouteAsync(string url, CancellationToken ct = default) =>
        (await ProbeTransmissionRoutesAsync(url, ct)).V2;

    /// <summary>
    /// Whether the server at <paramref name="url"/> offers <c>POST /v2/incident/summary</c>.
    /// Same probe and cache as <see cref="HasTransmissionRouteAsync"/>.
    /// </summary>
    public async Task<bool> HasIncidentSummaryRouteAsync(string url, CancellationToken ct = default) =>
        (await ProbeTransmissionRoutesAsync(url, ct)).IncidentSummary;

    /// <summary>Whether the server at <paramref name="url"/> offers <c>POST /v2/unit-status</c>.</summary>
    public async Task<bool> HasUnitStatusRouteAsync(string url, CancellationToken ct = default) =>
        (await ProbeTransmissionRoutesAsync(url, ct)).UnitStatus;

    /// <summary>
    /// What a fire or EMS call says about its units, from the configured server's
    /// <c>/v2/unit-status</c>; empty when it says nothing, the server lacks the endpoint or it failed.
    /// <paramref name="speaker"/> names the only field radio heard, and <paramref name="towns"/> are the
    /// other towns whose units may be heard.
    /// </summary>
    public async Task<IReadOnlyList<UnitStatus>> ReadUnitStatusAsync(string text, string? speaker, string? city, string? state,
        IReadOnlyList<string> towns, CancellationToken ct = default, string? server = null)
    {
        var baseUrl = server ?? await GetConfiguredUrlAsync();
        var cleaned = CleanField(text, MaxTransmissionTextLength);
        if (baseUrl == null || cleaned == null || !(await ProbeTransmissionRoutesAsync(baseUrl, ct)).UnitStatus) return [];
        try
        {
            var client = _httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(10);
            using var resp = await client.PostAsJsonAsync($"{baseUrl}/v2/unit-status", new
            {
                calls = new[] { new { text = cleaned, speaker = CleanField(speaker, MaxShortFieldLength) } },
                defaultCity = CleanField(city, MaxShortFieldLength),
                defaultState = CleanField(state, MaxShortFieldLength),
                towns = towns.Select(t => CleanField(t, MaxShortFieldLength)).OfType<string>().Take(200),
            }, ct);
            resp.EnsureSuccessStatusCode();
            var json = await resp.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            return json.GetProperty("statuses")[0].EnumerateArray()
                .Select(s => new UnitStatus(Str(s, "unit"), Str(s, "status") ?? ""))
                .Where(s => s.Status.Length > 0).ToList();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Unit tracking is an extra: the call is still analyzed without it.
            _logger.LogWarning(ex, "Reading unit statuses failed at {Url}", SafeForLog(baseUrl));
            return [];
        }
    }

    private async Task<Capabilities> ProbeTransmissionRoutesAsync(string url, CancellationToken ct)
    {
        var baseUrl = Normalize(url);
        if (_capabilityCache.TryGetValue(baseUrl, out var cached) && DateTime.UtcNow - cached.CheckedUtc < CapabilityCacheTtl)
        {
            return cached.Caps;
        }

        bool v1 = false, v2 = false, summary = false, units = false;
        var history = HistoryLimits.Default;
        try
        {
            var client = _httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(10);
            using var resp = await client.GetAsync($"{baseUrl}/swagger/v1/swagger.json", ct);
            if (resp.IsSuccessStatusCode)
            {
                var json = await resp.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
                if (json.ValueKind == JsonValueKind.Object
                    && json.TryGetProperty("paths", out var paths) && paths.ValueKind == JsonValueKind.Object)
                {
                    v1 = HasPost(paths, "/transmission");
                    v2 = HasPost(paths, "/v2/transmission");
                    summary = HasPost(paths, "/v2/incident/summary");
                    units = HasPost(paths, "/v2/unit-status");
                }
            }
            // Servers since 0.1.57 report their history limits; older ones take the defaults.
            if (v2)
            {
                using var health = await client.GetAsync($"{baseUrl}/health", ct);
                if (health.IsSuccessStatusCode)
                    history = ReadHistoryLimits(await health.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Capability probe failed for {Url}", SafeForLog(baseUrl));
        }

        var caps = new Capabilities(v1, v2, summary, units, history);
        _capabilityCache[baseUrl] = (caps, DateTime.UtcNow);
        return caps;
    }

    internal static HistoryLimits ReadHistoryLimits(JsonElement health)
    {
        static int? Read(JsonElement e, string name) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.TryGetInt32(out var n) && n > 0 ? n : null;
        return new HistoryLimits(Read(health, "maxHistoryCalls") ?? MaxHistoryItems,
            Read(health, "maxHistoryCharacters") ?? MaxHistoryTextLength);
    }

    /// <summary>
    /// The history to send to the server at <paramref name="url"/>: the <see cref="HistoryCallsSetting"/>
    /// number of calls (default 10), but never more calls or text than the server accepts.
    /// </summary>
    public async Task<HistoryLimits> GetHistoryLimitsAsync(string url, CancellationToken ct = default)
    {
        var server = (await ProbeTransmissionRoutesAsync(url, ct)).History;
        var wanted = int.TryParse(await _db.GetSettingAsync(HistoryCallsSetting), out var n)
            ? Math.Clamp(n, 1, MaxHistoryCallsSetting) : MaxHistoryItems;
        return server with { Calls = Math.Min(wanted, server.Calls) };
    }

    private static bool HasPost(JsonElement paths, string route) =>
        paths.TryGetProperty(route, out var r) && r.ValueKind == JsonValueKind.Object && r.TryGetProperty("post", out _);

    /// <summary>
    /// Sends a transcript to the configured server's <c>/transmission</c> endpoint. Returns
    /// an insight with <see cref="TransmissionInsight.IsIncident"/> false for routine chatter,
    /// or null when the server could not be reached or failed, so the caller can retry later.
    /// <see cref="TransmissionInsight.TransmissionId"/> is left for the caller to fill in.
    /// <paramref name="defaultCity"/>/<paramref name="defaultState"/> (from the channel the
    /// call came in on) ground geocoding; blank leaves it to the server's default area.
    /// <paramref name="server"/> is the server to ask; the main one when null.
    /// </summary>
    public async Task<TransmissionInsight?> ExtractTransmissionAsync(string text, string? service, string? defaultCity = null, string? defaultState = null, CancellationToken ct = default, string? server = null)
    {
        var baseUrl = server ?? await GetConfiguredUrlAsync();
        if (baseUrl == null) return null;
        if (string.IsNullOrWhiteSpace(text)) return null;

        var trimmed = text.Trim();
        if (trimmed.Length > MaxTransmissionTextLength) trimmed = trimmed[..MaxTransmissionTextLength];

        try
        {
            var client = _httpClientFactory.CreateClient();
            client.Timeout = await GetTimeoutAsync();
            // Optional locality that grounds geocoding (the server falls back to its own
            // configured default area). A city/state spoken in the call still wins.
            var body = JsonSerializer.Serialize(new { text = trimmed, service, defaultCity = Blank(defaultCity), defaultState = Blank(defaultState) });
            using var content = new StringContent(body, Encoding.UTF8, "application/json");
            using var resp = await client.PostAsync($"{baseUrl}/transmission", content, ct);
            if (!resp.IsSuccessStatusCode)
            {
                var err = await resp.Content.ReadAsStringAsync(ct);
                _logger.LogWarning("Transmission analysis failed (HTTP {Code}): {Body}", (int)resp.StatusCode, err);
                ReportStatus(AiWork.Analysis, baseUrl, resp.StatusCode);
                return null;
            }

            var json = await resp.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            return ParseTransmission(json);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error calling transmission analysis at {Url}", SafeForLog(baseUrl));
            _pool.ReportFailure(AiWork.Analysis, baseUrl);
            return null;
        }
    }

    /// <summary>
    /// Sends the call to <c>/v2/transmission</c> with earlier calls on the channel as context.
    /// Same contract as <see cref="ExtractTransmissionAsync"/>; the insight also carries
    /// <see cref="TransmissionInsight.RelatedCallId"/> (only ever one of the history ids sent)
    /// and <see cref="TransmissionInsight.LocationSource"/>. <paramref name="history"/> is
    /// oldest first; it is trimmed to the server's limits rather than risk a 400.
    /// </summary>
    public async Task<TransmissionInsight?> ExtractTransmissionV2Async(TransmissionV2Call current, IReadOnlyList<TransmissionV2Call> history, string? service, string? defaultCity = null, string? defaultState = null, CancellationToken ct = default, HistoryLimits? limits = null, string? server = null)
    {
        var baseUrl = server ?? await GetConfiguredUrlAsync();
        if (baseUrl == null) return null;

        var request = BuildTransmissionV2Request(current, history, service, defaultCity, defaultState, limits);
        if (request == null) return null;

        try
        {
            var client = _httpClientFactory.CreateClient();
            client.Timeout = await GetTimeoutAsync();
            using var content = new StringContent(request.ToJsonString(), Encoding.UTF8, "application/json");
            using var resp = await client.PostAsync($"{baseUrl}/v2/transmission", content, ct);
            if (!resp.IsSuccessStatusCode)
            {
                var err = await resp.Content.ReadAsStringAsync(ct);
                _logger.LogWarning("Transmission v2 analysis failed (HTTP {Code}): {Body}", (int)resp.StatusCode, err);
                ReportStatus(AiWork.Analysis, baseUrl, resp.StatusCode);
                return null;
            }

            var json = await resp.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            var insight = ParseTransmission(json);

            // Only trust a link to a call we actually sent.
            var sentIds = (request["history"] as JsonArray)?
                .Select(h => h?["id"]?.GetValue<string>())
                .Where(id => id != null)
                .ToHashSet() ?? new HashSet<string?>();
            if (insight.RelatedCallId != null && !sentIds.Contains(insight.RelatedCallId)) insight.RelatedCallId = null;
            return insight;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error calling transmission v2 analysis at {Url}", SafeForLog(baseUrl));
            _pool.ReportFailure(AiWork.Analysis, baseUrl);
            return null;
        }
    }

    /// <summary>
    /// Builds a <c>/v2/transmission</c> body that satisfies the server's limits: texts trimmed to
    /// 2,000 characters, history within <paramref name="limits"/> (by default 10 calls and 6,000
    /// characters of text; the oldest are dropped first), short fields to 100 and summaries to 500 characters, control
    /// characters removed, and no history call later than the current one. Returns null when
    /// the current call has no text.
    /// </summary>
    internal static JsonObject? BuildTransmissionV2Request(TransmissionV2Call current, IReadOnlyList<TransmissionV2Call> history, string? service, string? defaultCity, string? defaultState, HistoryLimits? limits = null)
    {
        var (maxCalls, maxText) = limits ?? HistoryLimits.Default;
        var text = CleanField(current.Text, MaxTransmissionTextLength);
        if (text == null) return null;
        var currentTime = ParseUtc(current.Timestamp);

        var items = new List<(JsonObject Item, bool SharesUnit)>();
        foreach (var h in history)
        {
            var hText = CleanField(h.Text, MaxTransmissionTextLength);
            if (hText == null) continue;
            var hTime = ParseUtc(h.Timestamp);
            if (hTime != null && currentTime != null && hTime > currentTime) continue;

            var item = CallFields(h, hText, hTime);
            item["id"] = CleanField(h.Id, MaxShortFieldLength);
            item["callType"] = CleanField(h.CallType, MaxShortFieldLength);
            item["summary"] = CleanField(h.Summary, MaxSummaryLength);
            item["incidentId"] = CleanField(h.IncidentId, MaxShortFieldLength);
            item["incidentStatus"] = h.IncidentStatus is { } s && IncidentStatuses.Contains(s) ? s : null;
            item["address"] = CleanField(h.Address, MaxAddressLength);
            items.Add((item, h.SharesUnit));
        }

        // Keep the calls the current call's unit was heard in, then the most recent: they are
        // the likeliest to be what this call follows up. The oldest other call goes first.
        int Length(int i) => items[i].Item["text"]!.GetValue<string>().Length;
        var total = items.Select((_, i) => Length(i)).Sum();
        while (items.Count > maxCalls || total > maxText)
        {
            var drop = items.FindIndex(i => !i.SharesUnit);
            if (drop < 0) drop = 0;
            total -= Length(drop);
            items.RemoveAt(drop);
        }

        return new JsonObject
        {
            ["service"] = service is "police" or "fire" ? service : null,
            ["defaultCity"] = CleanLocality(defaultCity),
            ["defaultState"] = CleanLocality(defaultState),
            ["transmission"] = CallFields(current, text, currentTime),
            ["history"] = new JsonArray(items.Select(i => (JsonNode?)i.Item).ToArray()),
        };
    }

    private static JsonObject CallFields(TransmissionV2Call call, string text, DateTime? time) => new()
    {
        ["text"] = text,
        ["timestamp"] = time?.ToString("o", System.Globalization.CultureInfo.InvariantCulture),
        ["sourceId"] = call.SourceId,
        ["sourceAlias"] = CleanField(call.SourceAlias, MaxShortFieldLength),
        ["talkgroupId"] = call.TalkgroupId,
        ["talkgroupAlias"] = CleanField(call.TalkgroupAlias, MaxShortFieldLength),
        ["speakerChain"] = CleanSpeakerChain(call.SpeakerChain),
        ["speakers"] = call.Speakers is { Count: > 0 } speakers
            ? new JsonArray(speakers.Take(MaxSpeakers).Select(sp => (JsonNode?)new JsonObject
            {
                ["id"] = sp.Id,
                ["alias"] = CleanField(sp.Alias, MaxShortFieldLength),
                ["console"] = sp.Console,
            }).ToArray())
            : null,
    };

    private static DateTime? ParseUtc(string? value) =>
        DateTime.TryParse(value, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var utc)
            ? utc
            : null;

    /// <summary>Control characters become spaces; the result is trimmed and cut to <paramref name="max"/>. Blank is null.</summary>
    private static string? CleanField(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var chars = value.Select(c => char.IsControl(c) ? ' ' : c).ToArray();
        var cleaned = new string(chars).Trim();
        if (cleaned.Length > max) cleaned = cleaned[..max].TrimEnd();
        return cleaned.Length == 0 ? null : cleaned;
    }

    /// <summary>The server forbids commas in a locality, so one with a comma is left to its default.</summary>
    private static string? CleanLocality(string? value)
    {
        var cleaned = CleanField(value, MaxShortFieldLength);
        return cleaned != null && cleaned.Contains(',') ? null : cleaned;
    }

    /// <summary>
    /// A speaker chain ("1201 → 1 → 1201") longer than the limit is cut at a separator so no
    /// radio ID is truncated into a different one.
    /// </summary>
    private static string? CleanSpeakerChain(string? value)
    {
        var cleaned = CleanField(value, int.MaxValue);
        if (cleaned == null || cleaned.Length <= MaxShortFieldLength) return cleaned;
        var cut = cleaned[..MaxShortFieldLength];
        var sep = cut.LastIndexOf('→');
        return sep > 0 ? cut[..sep].TrimEnd() : null;
    }

    /// <summary>
    /// Maps a <c>/transmission</c> or <c>/v2/transmission</c> response to an insight. <c>{}</c>
    /// is routine chatter. The v2-only <c>relatedCallId</c> and <c>locationSource</c> are null
    /// in a v1 response.
    /// </summary>
    internal static TransmissionInsight ParseTransmission(JsonElement json)
    {
        var insight = new TransmissionInsight { AnalyzedAt = DateTime.UtcNow.ToString("o") };
        if (json.ValueKind != JsonValueKind.Object) return insight;

        insight.CallType = Str(json, "callType");
        insight.Service = Str(json, "service");
        insight.Summary = Str(json, "summary");
        insight.IncidentStatus = Str(json, "incidentStatus");

        if (json.TryGetProperty("location", out var loc) && loc.ValueKind == JsonValueKind.Object)
        {
            insight.Address = Str(loc, "address");
            insight.PlaceName = Str(loc, "placeName");
            insight.CrossStreet = Str(loc, "crossStreet");
            insight.City = Str(loc, "city");
            insight.State = Str(loc, "state");
            if (loc.TryGetProperty("geocode", out var geo) && geo.ValueKind == JsonValueKind.Object)
            {
                insight.MatchedAddress = Str(geo, "matchedAddress");
                insight.Lat = Num(geo, "latitude");
                insight.Lon = Num(geo, "longitude");
                // A (0,0) or out-of-range fix is not a real location.
                if (insight.Lat is not { } la || insight.Lon is not { } lo || Math.Abs(la) > 90 || Math.Abs(lo) > 180 || (la == 0 && lo == 0))
                {
                    insight.Lat = insight.Lon = null;
                }
            }
        }

        insight.RelatedCallId = Str(json, "relatedCallId");
        if (json.TryGetProperty("earlierCallIds", out var earlier) && earlier.ValueKind == JsonValueKind.Array)
            insight.EarlierCallIds = earlier.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToList();
        var locationSource = Str(json, "locationSource");
        insight.LocationSource = locationSource is "transmission" or "history" ? locationSource : null;

        insight.IsIncident = !string.IsNullOrWhiteSpace(insight.CallType);
        return insight;
    }

    // ---- Incident summaries (/v2/incident/summary) ----

    private static readonly HashSet<string> IncidentStatuses = new() { "dispatched", "en_route", "on_scene", "cleared" };

    /// <summary>
    /// Summarizes one incident's calls with the configured server's <c>/v2/incident/summary</c>.
    /// <paramref name="calls"/> may be in any order and is trimmed to the server's limits. Returns
    /// null when nothing could be sent or the server failed; the text is returned as the server
    /// gave it. <see cref="IncidentSummary.IncidentId"/> is left for the caller to fill in.
    /// </summary>
    public async Task<IncidentSummary?> SummarizeIncidentAsync(string? service, IReadOnlyList<IncidentSummaryCall> calls, CancellationToken ct = default, string? server = null)
    {
        var baseUrl = server ?? await GetConfiguredUrlAsync();
        if (baseUrl == null) return null;

        var request = BuildIncidentSummaryRequest(service, calls);
        if (request == null) return null;

        try
        {
            var client = _httpClientFactory.CreateClient();
            client.Timeout = await GetTimeoutAsync();
            using var content = new StringContent(request.ToJsonString(), Encoding.UTF8, "application/json");
            using var resp = await client.PostAsync($"{baseUrl}/v2/incident/summary", content, ct);
            if (!resp.IsSuccessStatusCode)
            {
                var err = await resp.Content.ReadAsStringAsync(ct);
                _logger.LogWarning("Incident summary failed (HTTP {Code}): {Body}", (int)resp.StatusCode, err);
                ReportStatus(AiWork.Analysis, baseUrl, resp.StatusCode);
                return null;
            }

            var json = await resp.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            var summary = ParseIncidentSummary(json);
            if (summary == null) return null;
            summary.CallCount = (request["calls"] as JsonArray)?.Count ?? 0;
            return summary;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error calling incident summary at {Url}", SafeForLog(baseUrl));
            _pool.ReportFailure(AiWork.Analysis, baseUrl);
            return null;
        }
    }

    /// <summary>
    /// Builds a <c>/v2/incident/summary</c> body that satisfies the server's limits: at most 20
    /// calls with unique ids, the first two and the most recent (ids over 100 characters are left out rather than cut, which
    /// could make two the same), texts trimmed to 2,000 characters and 8,000 in total (the
    /// calls in between are dropped first), aliases and call types to 100, summaries to 500 and addresses
    /// to 200 characters, control characters removed and an unknown status sent as null. Calls
    /// are sent oldest first. Returns null when no call has text.
    /// </summary>
    internal static JsonObject? BuildIncidentSummaryRequest(string? service, IReadOnlyList<IncidentSummaryCall> calls)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var candidates = new List<(IncidentSummaryCall Call, string Id, string Text, DateTime? Time)>();
        foreach (var c in calls)
        {
            var id = CleanField(c.Id, int.MaxValue);
            if (id == null || id.Length > MaxShortFieldLength || !seen.Add(id)) continue;
            var text = CleanField(c.Text, MaxTransmissionTextLength);
            if (text == null) continue;
            candidates.Add((c, id, text, ParseUtc(c.Timestamp)));
        }

        // When there is too much: the first calls say what was reported and where, the latest where
        // things stand. The calls in between go first, oldest before newest.
        var ordered = candidates.OrderBy(c => c.Time ?? DateTime.MinValue).ToList();
        var total = 0;
        var kept = new HashSet<string>();
        foreach (var c in ordered.Take(FirstIncidentCalls).Concat(ordered.Skip(FirstIncidentCalls).Reverse()))
        {
            if (kept.Count == MaxIncidentCalls || total + c.Text.Length > MaxIncidentTextLength) break;
            total += c.Text.Length;
            kept.Add(c.Id);
        }
        if (kept.Count == 0) return null;

        var items = ordered.Where(c => kept.Contains(c.Id)).Select(c => (JsonNode?)new JsonObject
        {
            ["id"] = c.Id,
            ["text"] = c.Text,
            ["timestamp"] = c.Time?.ToString("o", System.Globalization.CultureInfo.InvariantCulture),
            ["sourceId"] = c.Call.SourceId,
            ["sourceAlias"] = CleanField(c.Call.SourceAlias, MaxShortFieldLength),
            ["talkgroupId"] = c.Call.TalkgroupId,
            ["talkgroupAlias"] = CleanField(c.Call.TalkgroupAlias, MaxShortFieldLength),
            ["callType"] = CleanField(c.Call.CallType, MaxShortFieldLength),
            ["summary"] = CleanField(c.Call.Summary, MaxSummaryLength),
            ["incidentStatus"] = c.Call.IncidentStatus is { } s && IncidentStatuses.Contains(s) ? s : null,
            ["address"] = CleanField(c.Call.Address, MaxAddressLength),
            ["matchedAddress"] = CleanField(c.Call.MatchedAddress, MaxAddressLength),
        }).ToArray();

        return new JsonObject
        {
            ["service"] = service is "police" or "fire" ? service : null,
            ["calls"] = new JsonArray(items),
        };
    }

    /// <summary>
    /// Maps a <c>/v2/incident/summary</c> response. The headline, summary and timeline text are
    /// kept exactly as returned. Null when the response has neither a headline nor a summary.
    /// </summary>
    internal static IncidentSummary? ParseIncidentSummary(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object) return null;
        var summary = new IncidentSummary
        {
            Headline = Raw(json, "headline"),
            Summary = Raw(json, "summary"),
            CallType = Str(json, "callType"),
            Status = Str(json, "status") is { } st && IncidentStatuses.Contains(st) ? st : null,
            Omitted = json.TryGetProperty("omitted", out var o) && o.ValueKind == JsonValueKind.Number && o.TryGetInt32(out var n) && n > 0 ? n : 0,
            UpdatedAt = DateTime.UtcNow.ToString("o", System.Globalization.CultureInfo.InvariantCulture),
        };
        if (summary.Headline == null && summary.Summary == null) return null;

        if (json.TryGetProperty("units", out var units) && units.ValueKind == JsonValueKind.Array)
        {
            summary.Units = units.EnumerateArray()
                .Where(u => u.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(u.GetString()))
                .Select(u => u.GetString()!)
                .ToList();
        }
        if (json.TryGetProperty("timeline", out var timeline) && timeline.ValueKind == JsonValueKind.Array)
        {
            foreach (var t in timeline.EnumerateArray())
            {
                if (t.ValueKind != JsonValueKind.Object) continue;
                var ev = Raw(t, "event");
                if (ev == null) continue;
                summary.Timeline.Add(new IncidentTimelineEntry
                {
                    CallId = Raw(t, "callId") ?? string.Empty,
                    Time = Raw(t, "time"),
                    Unit = Raw(t, "unit"),
                    Event = ev,
                });
            }
        }
        return summary;
    }

    /// <summary>A string property exactly as sent (no trimming); null when missing or blank.</summary>
    private static string? Raw(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString())
            ? v.GetString()
            : null;

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString())
            ? v.GetString()!.Trim()
            : null;

    private static double? Num(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d) ? d : null;
}
