using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Channel = System.Threading.Channels.Channel;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;

namespace OpenScanner.Server.Services;

/// <summary>
/// AI call analysis. Each finished transcript is sent to the remote WhisperServer's
/// <c>/v2/transmission</c> endpoint with the channel's recent calls as context, or to
/// <c>/transmission</c> on servers without v2. It returns the call type, a summary, the incident
/// status and a geocoded location (or <c>{}</c> for routine chatter). The result is stored
/// in <c>transmission_insights</c> and re-broadcast on the live log so the map updates in
/// real time.
///
/// It runs only when the <c>AiFeaturesEnabled</c> setting is on, a remote server URL is
/// set, and that server advertises <c>/transmission</c>. Work runs on its own queue, one call
/// per AI server, so a slow LLM never holds up transcription. An on-demand backfill
/// analyzes transmissions that were transcribed before the feature was on; it yields to
/// the live queue the same way the transcription backfill does.
/// </summary>
public class IncidentAnalysisService : IHostedService, IDisposable
{
    /// <summary>The setting that turns AI features on.</summary>
    public const string EnabledSetting = "AiFeaturesEnabled";

    private const int BackfillBatchSize = 50;

    private readonly ITranscriptionService _transcription;
    private readonly IDatabase _db;
    private readonly RemoteTranscriptionClient _remote;
    private readonly ILogger<IncidentAnalysisService> _logger;

    // Live calls waiting, and the channels with a call being analyzed; guarded by _queueLock.
    private readonly object _queueLock = new();
    private readonly List<CallLog> _waiting = new();
    private readonly HashSet<(string?, double)> _busyChannels = new();
    // Signals the dispatcher that a call arrived or finished; one pending signal is enough.
    private readonly Channel<bool> _wake = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    private readonly CancellationTokenSource _cts = new();
    private Task? _worker;
    private int _disposed;

    // Serializes incident grouping and saving, so the live worker, the backfill and the
    // start-up regrouping never both open a new incident for the same call pair.
    private readonly SemaphoreSlim _groupLock = new(1, 1);

    // Backfill state, guarded by _lock.
    private readonly object _lock = new();
    private CancellationTokenSource? _backfillCts;
    private bool _running;
    private int _total, _processed, _succeeded, _failed;
    private string? _current, _startedUtc, _finishedUtc, _message;

    /// <summary>
    /// Raised when a transmission has been analyzed as an incident. The log's
    /// <see cref="CallLog.Insight"/> is set.
    /// </summary>
    public event Action<CallLog>? OnInsightReady;

    public IncidentAnalysisService(ITranscriptionService transcription, IDatabase db, RemoteTranscriptionClient remote, ILogger<IncidentAnalysisService> logger)
    {
        _transcription = transcription;
        _db = db;
        _remote = remote;
        _logger = logger;
        Summaries = new IncidentSummaryService(db, remote, logger);
    }

    /// <summary>Incident summaries, refreshed as calls join an incident.</summary>
    public IncidentSummaryService Summaries { get; }

    /// <summary>Number of live transcripts waiting to be analyzed.</summary>
    public int QueuedCount { get { lock (_queueLock) return _waiting.Count; } }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _transcription.OnTranscriptionCompleted += OnTranscriptionCompleted;
        _worker = Task.Run(() => DispatchLoop(_cts.Token));
        var token = _cts.Token;
        _ = Task.Run(async () =>
        {
            try { await GroupUngroupedAsync(token); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { _logger.LogWarning(ex, "Grouping existing incidents failed"); }
        });
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        _transcription.OnTranscriptionCompleted -= OnTranscriptionCompleted;
        StopBackfill();
        if (Volatile.Read(ref _disposed) == 0) _cts.Cancel();
        return Task.CompletedTask;
    }

    // Raised on a transcription worker thread: just enqueue.
    private void OnTranscriptionCompleted(CallLog log)
    {
        if (string.IsNullOrWhiteSpace(log.Transcription)) return;
        lock (_queueLock) _waiting.Add(log);
        _wake.Writer.TryWrite(true);
    }

    /// <summary>Keeps as many live calls in analysis as there are AI servers.</summary>
    private async Task DispatchLoop(CancellationToken ct)
    {
        try
        {
            while (await _wake.Reader.WaitToReadAsync(ct))
            {
                _wake.Reader.TryRead(out _);
                var servers = 1;
                try { servers = Math.Max(1, (await _remote.GetServerUrlsAsync()).Count); }
                catch (Exception ex) { _logger.LogWarning(ex, "Could not read the AI servers"); }
                while (TakeNext(servers) is { } log) _ = Task.Run(() => RunAsync(log, ct), CancellationToken.None);
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }

    private static (string?, double) ChannelKey(CallLog log) => (log.AlphaTag, Math.Round(log.Frequency, 4));

    /// <summary>
    /// The next call to analyze, or null when <paramref name="limit"/> are running or none can start.
    /// A channel has one call in analysis at a time and its oldest goes first, because the calls
    /// before it are its context.
    /// </summary>
    private CallLog? TakeNext(int limit)
    {
        lock (_queueLock)
        {
            if (_busyChannels.Count >= limit) return null;
            var first = _waiting.Find(l => !_busyChannels.Contains(ChannelKey(l)));
            if (first == null) return null;
            var key = ChannelKey(first);
            var next = _waiting.Where(l => ChannelKey(l) == key).MinBy(l => l.Timestamp, StringComparer.Ordinal)!;
            _waiting.Remove(next);
            _busyChannels.Add(key);
            return next;
        }
    }

    private async Task RunAsync(CallLog log, CancellationToken ct)
    {
        try
        {
            await AnalyzeAsync(log, ct);
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            // Shutting down.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "AI analysis failed for {Id}", log.Id);
        }
        finally
        {
            lock (_queueLock) _busyChannels.Remove(ChannelKey(log));
            _wake.Writer.TryWrite(true);
        }
    }

    /// <summary>
    /// Whether AI analysis can run now: enabled in settings, and a configured server
    /// supports <c>/transmission</c>.
    /// </summary>
    public async Task<bool> IsActiveAsync(CancellationToken ct = default)
    {
        var enabled = await _db.GetSettingAsync(EnabledSetting);
        if (!string.Equals(enabled, "true", StringComparison.OrdinalIgnoreCase)) return false;
        return await _remote.FindServerAsync(_remote.CanAnalyzeAsync, ct) != null;
    }

    /// <summary>
    /// Analyzes one transmission if AI analysis is active and the transcript is worth
    /// sending. Returns the stored insight, or null when it was skipped or every server
    /// failed (in which case nothing is stored, so the backfill can retry it).
    /// </summary>
    internal async Task<TransmissionInsight?> AnalyzeAsync(CallLog log, CancellationToken ct)
    {
        if (!IsWorthAnalyzing(log.Transcription)) return null;
        if (!await IsActiveAsync(ct)) return null;

        // The channel's city/state grounds the geocoder when the call doesn't name a town.
        var channel = await _db.GetChannelByFrequencyAsync(log.Frequency);
        var service = ServiceHint(log.AlphaTag, log.Description);

        TransmissionInsight? insight = null;
        IReadOnlyList<UnitStatus> heard = [];
        string? speaker = null;
        var tried = new HashSet<string>();
        while (insight == null && await _remote.AcquireAnalysisAsync(_remote.CanAnalyzeAsync, tried, ct) is { } lease)
        {
            using (lease)
            {
                tried.Add(lease.Url);
                insight = await ExtractAsync(log, service, channel, lease.Url, ct);
                if (insight != null) (heard, speaker) = await HearUnitsAsync(log, service, channel, lease.Url, ct);
            }
        }
        if (insight == null) return null;

        insight.TransmissionId = log.Id;
        IReadOnlyList<string> reunited;
        await _groupLock.WaitAsync(ct);
        try
        {
            insight.IncidentId = await ResolveIncidentAsync(insight.IsIncident, insight.RelatedCallId, new GroupingCall(
                log.Id, log.Timestamp, log.AlphaTag, log.Transcription, insight.Service, insight.CallType,
                insight.Address, insight.MatchedAddress, insight.Lat, insight.Lon));
            if (!insight.IsIncident && insight.IncidentId is { } commanded)
            {
                // Command traffic is part of its incident even when the AI took it for chatter.
                var first = await _db.GetInsightAsync(commanded);
                insight.IsIncident = true;
                insight.CallType = first?.CallType ?? "other";
                insight.Service = first?.Service ?? service;
                insight.Summary = "Radio traffic with command at the scene";
            }
            reunited = await ReuniteAsync(insight);
            if (heard.Count > 0) await FollowUnitsAsync(log, insight, heard, speaker);
            await _db.SaveInsightAsync(insight);
        }
        finally
        {
            _groupLock.Release();
        }

        // The incident has a new call: summarize it again once its calls go quiet.
        if (insight.IncidentId is { } incidentId) Summaries.Schedule(incidentId);

        if (insight.IsIncident)
        {
            log.Insight = insight;
            _logger.LogInformation("AI analysis for {Id}: {CallType}, {Location}", log.Id, insight.CallType,
                insight.Lat.HasValue ? "located" : "no map location");
            OnInsightReady?.Invoke(log);
        }
        foreach (var id in reunited)
        {
            if (await _db.GetTransmissionByIdAsync(id) is not { } earlier) continue;
            earlier.Insight = await _db.GetInsightAsync(id);
            OnInsightReady?.Invoke(earlier);
        }
        return insight;
    }

    /// <summary>Analyzes a call on one server, with its channel's history when the server takes it. Null when it failed.</summary>
    private async Task<TransmissionInsight?> ExtractAsync(CallLog log, string? service, Models.Channel? channel, string url, CancellationToken ct)
    {
        if (!await _remote.HasTransmissionV2RouteAsync(url, ct))
            return await _remote.ExtractTransmissionAsync(log.Transcription!, service, channel?.City, channel?.State, ct, url);
        var limits = await _remote.GetHistoryLimitsAsync(url, ct);
        var (current, history) = await BuildV2ContextAsync(log, limits.Calls);
        return await _remote.ExtractTransmissionV2Async(current, history, service, channel?.City, channel?.State, ct, limits, url);
    }

    /// <summary>
    /// Moves the earlier calls this one explains into its incident ("EMD pending for Madeline Court",
    /// then the dispatch to 4 Madeline Court), and returns their ids. A call that has since been
    /// placed or joined by another stays where it is. Call with <see cref="_groupLock"/> held.
    /// </summary>
    private async Task<IReadOnlyList<string>> ReuniteAsync(TransmissionInsight insight)
    {
        var moved = new List<string>();
        if (!insight.IsIncident) return moved;
        foreach (var id in insight.EarlierCallIds.Where(id => id != insight.TransmissionId).Distinct())
        {
            if (await _db.GetInsightAsync(id) is not { IsIncident: true, Lat: null, Address: null } earlier) continue;
            if (earlier.IncidentId is { } own && (own != id || own == insight.IncidentId || (await _db.GetIncidentCallsAsync(id, 3)).Count() > 1)) continue;
            insight.IncidentId ??= insight.TransmissionId;
            await _db.MoveToIncidentAsync(id, insight.IncidentId);
            moved.Add(id);
        }
        return moved;
    }

    /// <summary>
    /// What a fire or EMS call says about its units, and the name of the unit speaking when only one
    /// was heard. Police are left out: officers share cars, so neither radio nor number stays put.
    /// </summary>
    private async Task<(IReadOnlyList<UnitStatus> Heard, string? Speaker)> HearUnitsAsync(CallLog log, string? service, Models.Channel? channel, string server, CancellationToken ct)
    {
        if (service != "fire" || ParseTime(log.Timestamp) is not { } when) return ([], null);
        // The server that analyzed the call, or another when that one is too old to read units.
        var url = await _remote.HasUnitStatusRouteAsync(server, ct) ? server : await _remote.FindServerAsync(_remote.HasUnitStatusRouteAsync, ct);
        if (url == null) return ([], null);
        var aliases = (await _db.GetAliasesAsync())
            .Where(a => a.AlphaTag == log.AlphaTag && Math.Abs(a.Frequency - log.Frequency) < 0.0005).ToList();
        string? Alias(int id) => AliasName(aliases, "SRC", id);
        var radios = await GetChannelRadiosAsync(log.AlphaTag, log.Frequency, when, log.Id);
        var units = UnitRadios.Units(log.SpeakerChain, log.SourceID, radios, Alias);
        var speaker = units.Count == 1 ? Alias(units.First()) : null;
        var towns = ((await _db.GetAllChannelsAsync()) ?? []).SelectMany(c => (c.City ?? "").Split('/'))
            .Select(c => c.Trim()).Where(c => c.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return (await _remote.ReadUnitStatusAsync(log.Transcription!, speaker, channel?.City, channel?.State, towns, ct, url), speaker);
    }

    /// <summary>
    /// Updates the unit board from a call and lets it correct the analysis. A call with no place of
    /// its own that is about a unit on an incident joins that incident, even when the AI took it for
    /// chatter ("Rescue 2, you're available"), and the incident's status follows its units.
    /// Call with <see cref="_groupLock"/> held.
    /// </summary>
    private async Task FollowUnitsAsync(CallLog log, TransmissionInsight insight, IReadOnlyList<UnitStatus> heard, string? speaker)
    {
        var when = ParseTime(log.Timestamp)!.Value;
        var now = when.ToString("o", CultureInfo.InvariantCulture);
        // An earlier analysis of this same call must not count as what was known before it.
        await _db.SaveUnitStatusesAsync(log.Id, []);
        var board = await _db.GetUnitBoardAsync(log.AlphaTag ?? "", log.Frequency,
            (when - UnitBoard.Window).ToString("o", CultureInfo.InvariantCulture), now);

        var placeless = insight.Address is null && insight.PlaceName is null && insight.Lat is null;
        if ((insight.IncidentId is null || insight.IncidentId == log.Id) && placeless
            && UnitBoard.IncidentOf(heard, speaker, board, when) is { } joined
            && await _db.GetInsightAsync(joined) is { IsIncident: true } first)
        {
            if (!insight.IsIncident)
            {
                insight.IsIncident = true;
                insight.CallType = first.CallType;
                insight.Service = first.Service;
                insight.Summary = UnitBoard.Describe(heard);
            }
            insight.IncidentId = joined;
        }
        else if (insight.IncidentId is null && insight.IsIncident && heard.Any(s => s.Unit is not null))
        {
            // Its units need an incident to be on, so that their next calls can find it.
            insight.IncidentId = log.Id;
        }

        var before = insight.IncidentId is { } id ? await _db.GetIncidentUnitsAsync([id], now) : [];
        var changes = UnitBoard.Changes(insight.IncidentId, heard, board, before);
        foreach (var row in changes)
        {
            row.TransmissionId = log.Id;
            row.AlphaTag = log.AlphaTag ?? "";
            row.Frequency = log.Frequency;
            row.Timestamp = now;
        }
        await _db.SaveUnitStatusesAsync(log.Id, changes);
        if (insight.IncidentId is { } incident)
            insight.IncidentStatus = UnitBoard.IncidentStatus(insight.IncidentStatus, await _db.GetIncidentUnitsAsync([incident], now));
    }

    private static DateTime? ParseTime(string? value) =>
        DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t) ? t : null;

    /// <summary>
    /// The incident a call belongs to. A call naming its command ("Henry Street Command") joins the
    /// incident on that street, whatever the AI made of it. A call the server linked to an earlier one joins that
    /// call's incident directly, even when neither has coordinates (e.g. "Engine 1 on scene"
    /// after a dispatch that could not be located): the earlier call then starts the incident.
    /// Otherwise <see cref="IncidentGrouping"/> decides. Call with <see cref="_groupLock"/> held.
    /// </summary>
    private async Task<string?> ResolveIncidentAsync(bool isIncident, string? relatedCallId, GroupingCall call)
    {
        if (await IncidentGrouping.CommandIncidentAsync(_db, call) is { } commanded) return commanded;
        if (!isIncident) return null;
        if (relatedCallId is not null && await _db.GetInsightAsync(relatedCallId) is { } related)
        {
            if (related.IncidentId is { } joined) return joined;
            if (related.IsIncident)
            {
                await _db.SetIncidentIdAsync(relatedCallId, relatedCallId);
                return relatedCallId;
            }
        }
        return await IncidentGrouping.ResolveAsync(_db, call);
    }

    /// <summary>
    /// The current call and its history for <c>/v2/transmission</c>: up to
    /// <paramref name="maxCalls"/> earlier transcribed calls on the
    /// same channel, oldest first, with SRC/TG aliases, the radios heard in each call and any
    /// stored call type and summary. The calls a field unit of this call was heard in during the
    /// last <see cref="UnitRadios.UnitWindow"/> come first (see <see cref="UnitRadios.SelectHistory"/>),
    /// then the calls within <see cref="IncidentGrouping.Window"/>. History is bounded by the
    /// call's own timestamp, so a backfilled call only sees the calls that came before it.
    /// </summary>
    internal async Task<(TransmissionV2Call Current, IReadOnlyList<TransmissionV2Call> History)> BuildV2ContextAsync(CallLog log,
        int maxCalls = RemoteTranscriptionClient.MaxHistoryItems)
    {
        var aliases = (await _db.GetAliasesAsync())
            .Where(a => a.AlphaTag == log.AlphaTag && Math.Abs(a.Frequency - log.Frequency) < 0.0005)
            .ToList();
        string? Alias(int id) => AliasName(aliases, "SRC", id);

        if (!DateTime.TryParse(log.Timestamp, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var when))
        {
            return (ToV2Call(null, log.Transcription, log.Timestamp, log.SourceID, log.TargetID, log.SpeakerChain,
                null, null, aliases, UnitRadios.ChannelRadios.Unknown), Array.Empty<TransmissionV2Call>());
        }

        var radios = await GetChannelRadiosAsync(log.AlphaTag, log.Frequency, when, log.Id);
        var current = ToV2Call(null, log.Transcription, log.Timestamp, log.SourceID, log.TargetID, log.SpeakerChain,
            null, null, aliases, radios);
        var rows = await _db.GetChannelHistoryAsync(log.AlphaTag, log.Frequency,
            (when - UnitRadios.UnitWindow).ToString("o", CultureInfo.InvariantCulture),
            when.ToString("o", CultureInfo.InvariantCulture),
            log.Id, HistoryCandidates);
        var units = UnitRadios.Units(log.SpeakerChain, log.SourceID, radios, Alias);
        var history = UnitRadios.SelectHistory(units, rows, radios, Alias, when, IncidentGrouping.Window, maxCalls)
            .Select(h => ToV2Call(h.Row.Id, h.Row.Transcription, h.Row.Timestamp, h.Row.SourceID, h.Row.TargetID,
                h.Row.SpeakerChain, h.Row.CallType, h.Row.Summary, aliases, radios) with
            {
                SharesUnit = h.SharesUnit,
                IncidentId = h.Row.IncidentId,
                IncidentStatus = h.Row.IncidentStatus,
                Address = h.Row.Address,
            })
            .ToList();
        return (current, history);
    }

    // How many of the channel's calls in the unit window are considered for history.
    internal const int HistoryCandidates = 200;
    // How many of the channel's calls in the console window are counted.
    private const int ConsoleSampleSize = 2000;

    // Console classification per channel and hour; a day of traffic changes little in an hour.
    private readonly Dictionary<(string?, double, DateTime), UnitRadios.ChannelRadios> _radioCache = new();
    private readonly object _radioLock = new();

    /// <summary>Which radios on the channel are consoles, from the day of traffic before <paramref name="when"/>.</summary>
    private async Task<UnitRadios.ChannelRadios> GetChannelRadiosAsync(string? alphaTag, double frequency, DateTime when, string excludeId)
    {
        var hour = new DateTime(when.Year, when.Month, when.Day, when.Hour, 0, 0, DateTimeKind.Utc);
        var key = (alphaTag, Math.Round(frequency, 4), hour);
        lock (_radioLock)
        {
            if (_radioCache.TryGetValue(key, out var cached)) return cached;
        }
        var rows = await _db.GetChannelHistoryAsync(alphaTag ?? string.Empty, frequency,
            (hour - UnitRadios.ConsoleWindow).ToString("o", CultureInfo.InvariantCulture),
            hour.ToString("o", CultureInfo.InvariantCulture), excludeId, ConsoleSampleSize);
        var radios = UnitRadios.Classify(rows.Select(r => (r.SpeakerChain, r.SourceID)));
        lock (_radioLock)
        {
            if (_radioCache.Count > 256) _radioCache.Clear();
            _radioCache[key] = radios;
        }
        return radios;
    }

    /// <summary>One call for <c>/v2/transmission</c>, with its SRC and TG named from the channel's aliases.</summary>
    internal static TransmissionV2Call ToV2Call(string? id, string? text, string? timestamp, int? sourceId, int? talkgroupId,
        string? speakerChain, string? callType, string? summary, IReadOnlyList<RadioAlias> channelAliases,
        UnitRadios.ChannelRadios? radios = null) => new()
    {
        Id = id,
        Text = text ?? string.Empty,
        Timestamp = timestamp,
        SourceId = sourceId,
        SourceAlias = AliasName(channelAliases, "SRC", sourceId),
        TalkgroupId = talkgroupId,
        TalkgroupAlias = AliasName(channelAliases, "TG", talkgroupId),
        SpeakerChain = speakerChain,
        CallType = callType,
        Summary = summary,
        Speakers = UnitRadios.Heard(speakerChain, sourceId).Select(radio =>
        {
            var alias = AliasName(channelAliases, "SRC", radio);
            return new TransmissionV2Speaker(radio, alias,
                (radios ?? UnitRadios.ChannelRadios.Unknown).IsConsole(radio, alias));
        }).ToList(),
    };

    internal static string? AliasName(IReadOnlyList<RadioAlias> aliases, string kind, int? value) =>
        value is { } v
            ? aliases.FirstOrDefault(a => string.Equals(a.Kind, kind, StringComparison.OrdinalIgnoreCase) && a.Value == v)?.Name
            : null;

    /// <summary>
    /// Assigns incident groups to stored calls that should have one, oldest first: located calls
    /// analyzed before grouping existed, and calls linked to one without a location, which older
    /// versions left out. Uses only what is stored; nothing is analyzed or summarized again.
    /// Returns how many were grouped.
    /// </summary>
    internal async Task<int> GroupUngroupedAsync(CancellationToken ct)
    {
        var pending = (await _db.GetUngroupedIncidentsAsync()).ToList();
        if (pending.Count == 0) return 0;

        foreach (var item in pending)
        {
            ct.ThrowIfCancellationRequested();
            await _groupLock.WaitAsync(ct);
            try
            {
                var id = await ResolveIncidentAsync(true, item.RelatedCallId, new GroupingCall(
                    item.TransmissionId, item.Timestamp, item.AlphaTag, item.Transcription, item.Service, item.CallType,
                    item.Address, item.MatchedAddress, item.Lat, item.Lon));
                if (id is not null) await _db.SetIncidentIdAsync(item.TransmissionId, id);
            }
            finally
            {
                _groupLock.Release();
            }
        }
        _logger.LogInformation("Grouped {Count} earlier call(s) into incidents.", pending.Count);
        return pending.Count;
    }

    /// <summary>A transcript needs at least two words to be worth an LLM call.</summary>
    internal static bool IsWorthAnalyzing(string? transcript) =>
        !string.IsNullOrWhiteSpace(transcript)
        && transcript.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length >= 2;

    private static readonly Regex FireWords = new(@"\b(fire|fd|ems|rescue|engine|ladder|medic|ambulance)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex PoliceWords = new(@"\b(pd|police|law|sheriff|trooper|patrol)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Guesses the service from the channel name/description, which the server uses
    /// instead of inferring it. Null when it is unclear, so the server decides.
    /// </summary>
    internal static string? ServiceHint(string? alphaTag, string? description)
    {
        var text = $"{alphaTag} {description}";
        var fire = FireWords.IsMatch(text);
        var police = PoliceWords.IsMatch(text);
        if (fire == police) return null;
        return fire ? "fire" : "police";
    }

    // ---- Backfill ----

    /// <summary>Status of the history analysis job.</summary>
    public BackfillStatus GetBackfillStatus()
    {
        lock (_lock)
        {
            return new BackfillStatus(_running, _total, _processed, _succeeded, _failed, _current, _startedUtc, _finishedUtc, _message);
        }
    }

    /// <summary>
    /// Starts analyzing past transcripts: only those from the last <paramref name="days"/> days,
    /// or all of them when null. No-op when already running.
    /// </summary>
    public bool StartBackfill(int? days = null)
    {
        // Fixed at start, so calls that arrive while it runs are left to the live queue.
        var sinceUtc = days is > 0
            ? DateTime.UtcNow.AddDays(-days.Value).ToString("o", CultureInfo.InvariantCulture)
            : null;
        lock (_lock)
        {
            if (_running) return false;
            _running = true;
            _total = _processed = _succeeded = _failed = 0;
            _current = null;
            _finishedUtc = null;
            _startedUtc = DateTime.UtcNow.ToString("o");
            _message = "Starting…";
            _backfillCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            var token = _backfillCts.Token;
            _ = Task.Run(() => RunBackfillAsync(sinceUtc, token));
        }
        _logger.LogInformation("AI analysis backfill started ({Range}).", days is > 0 ? $"last {days} day(s)" : "all history");
        return true;
    }

    /// <summary>Asks the history analysis job to stop after the current transmission.</summary>
    public void StopBackfill()
    {
        lock (_lock)
        {
            if (!_running) return;
            _backfillCts?.Cancel();
            _message = "Stopping…";
        }
    }

    private async Task RunBackfillAsync(string? sinceUtc, CancellationToken ct)
    {
        try
        {
            if (!await IsActiveAsync(ct))
            {
                lock (_lock) _message = "AI analysis is off or the remote server does not support it.";
                return;
            }

            var total = await _db.CountUnanalyzedAsync(sinceUtc);
            lock (_lock)
            {
                _total = total;
                _message = total == 0
                    ? (sinceUtc == null ? "Every transcribed call has been analyzed." : "Every transcribed call in that range has been analyzed.")
                    : $"Found {total} call(s) to analyze.";
            }

            // Rows that fail (server error) stay unanalyzed and would come back in the next
            // batch; remember them so one run never loops on the same rows.
            var attempted = new HashSet<string>();
            while (!ct.IsCancellationRequested)
            {
                var batch = (await _db.GetUnanalyzedAsync(BackfillBatchSize + attempted.Count, sinceUtc))
                    .Where(l => !attempted.Contains(l.Id))
                    .Take(BackfillBatchSize)
                    .ToList();
                if (batch.Count == 0) break;

                foreach (var log in batch)
                {
                    if (ct.IsCancellationRequested) break;

                    // Low priority: live transcripts go first.
                    while (!ct.IsCancellationRequested && QueuedCount > 0)
                    {
                        lock (_lock) _message = "Paused: yielding to live calls…";
                        await Task.Delay(2000, ct);
                    }
                    if (ct.IsCancellationRequested) break;

                    attempted.Add(log.Id);
                    lock (_lock) { _current = log.Id; _message = "Analyzing…"; }

                    TransmissionInsight? result;
                    if (IsWorthAnalyzing(log.Transcription))
                    {
                        result = await AnalyzeAsync(log, ct);
                    }
                    else
                    {
                        // Too short to send: record it as routine so it is not offered again.
                        result = new TransmissionInsight { TransmissionId = log.Id, AnalyzedAt = DateTime.UtcNow.ToString("o") };
                        await _db.SaveInsightAsync(result);
                    }

                    lock (_lock)
                    {
                        _processed++;
                        if (result != null) _succeeded++; else _failed++;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped; handled in finally.
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "AI analysis backfill failed");
            lock (_lock) _message = "Error: " + ex.Message;
        }
        finally
        {
            lock (_lock)
            {
                var cancelled = _backfillCts?.IsCancellationRequested == true;
                _running = false;
                _current = null;
                _finishedUtc = DateTime.UtcNow.ToString("o");
                if (cancelled) _message = $"Stopped. {_processed}/{_total} analyzed.";
                else if (_total > 0) _message = $"Done. {_succeeded} analyzed, {_failed} failed of {_total}.";
                _backfillCts?.Dispose();
                _backfillCts = null;
            }
            _logger.LogInformation("AI analysis backfill finished.");
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        // The service is registered as a singleton and as a hosted service that resolves to
        // that same instance, so the container disposes it twice. Only the first call counts.
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        _cts.Cancel();
        _cts.Dispose();
        _groupLock.Dispose();
        Summaries.Dispose();
        GC.SuppressFinalize(this);
    }
}
