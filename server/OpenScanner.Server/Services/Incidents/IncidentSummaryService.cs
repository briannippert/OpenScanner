using System.Collections.Concurrent;
using OpenScanner.Server.Devices;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;

namespace OpenScanner.Server.Services;

/// <summary>
/// Keeps an AI summary of each incident (headline, summary, status, units and a timeline) from
/// the AI server's <c>/v2/incident/summary</c>. When a call joins an incident, the incident is
/// summarized again once its calls have gone quiet for <see cref="Debounce"/>, so a burst of
/// dispatch, en route and on scene calls costs one LLM request instead of one per call. Only
/// incidents with two or more calls are summarized; a single call already has its own summary.
///
/// Servers without the endpoint are skipped, and nothing changes for them.
/// </summary>
public sealed class IncidentSummaryService : IDisposable
{
    /// <summary>At most this many calls of an incident are sent: the first two and the most recent.</summary>
    public const int MaxCalls = RemoteTranscriptionClient.MaxIncidentCalls;

    private readonly IDatabase _db;
    private readonly RemoteTranscriptionClient _remote;
    private readonly ILogger _logger;
    private readonly ConcurrentDictionary<string, ActivityTimer> _pending = new();
    // One summary at a time: the servers' LLMs are shared with live call analysis.
    private readonly SemaphoreSlim _runLock = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private int _disposed;

    /// <summary>Raised after a summary has been made and stored.</summary>
    public event Action<IncidentSummary>? OnSummaryReady;

    /// <summary>How long an incident must go without a new call before it is summarized.</summary>
    internal TimeSpan Debounce { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>The clock the debounce runs on; tests replace it to control time.</summary>
    internal TimeProvider Time { get; set; } = TimeProvider.System;

    public IncidentSummaryService(IDatabase db, RemoteTranscriptionClient remote, ILogger logger)
    {
        _db = db;
        _remote = remote;
        _logger = logger;
    }

    /// <summary>Incidents waiting for their debounce to end.</summary>
    internal int PendingCount => _pending.Count;

    /// <summary>
    /// A call has joined <paramref name="incidentId"/>: (re)start its countdown. The summary is
    /// made <see cref="Debounce"/> after the last call that joined.
    /// </summary>
    public void Schedule(string incidentId)
    {
        if (string.IsNullOrEmpty(incidentId) || Volatile.Read(ref _disposed) == 1) return;
        var timer = _pending.GetOrAdd(incidentId, _ => new ActivityTimer(Time));
        timer.Arm((int)Debounce.TotalMilliseconds, () =>
        {
            // Only this timer: a later Schedule may already have replaced it.
            _pending.TryRemove(new KeyValuePair<string, ActivityTimer>(incidentId, timer));
            _ = RunAsync(incidentId);
        });
    }

    private async Task RunAsync(string incidentId)
    {
        if (Volatile.Read(ref _disposed) == 1) return;
        try
        {
            await SummarizeAsync(incidentId, _cts.Token);
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Incident summary failed for {Id}", incidentId);
        }
    }

    /// <summary>
    /// Summarizes one incident now and stores the result. Returns null when the server lacks the
    /// endpoint, the incident has fewer than two transcribed calls, or the server failed.
    /// </summary>
    internal async Task<IncidentSummary?> SummarizeAsync(string incidentId, CancellationToken ct)
    {
        await _runLock.WaitAsync(ct);
        try
        {
            if (await _remote.FindServerAsync(_remote.HasIncidentSummaryRouteAsync, ct) == null) return null;

            var rows = (await _db.GetIncidentCallsAsync(incidentId, MaxCalls)).ToList();
            if (rows.Count < 2) return null;

            var aliases = (await _db.GetAliasesAsync()).ToList();
            var calls = rows.Select(r => ToCall(r, aliases)).ToList();
            // When police and fire are both on it, no service: either side's call type may fit.
            var services = rows.Select(r => r.Service).Where(s => s is "police" or "fire").Distinct().ToList();
            var service = services.Count == 1 ? services[0] : null;

            IncidentSummary? summary = null;
            var tried = new HashSet<string>();
            while (summary == null && await _remote.AcquireAnalysisAsync(_remote.HasIncidentSummaryRouteAsync, tried, ct) is { } lease)
            {
                using (lease)
                {
                    tried.Add(lease.Url);
                    summary = await _remote.SummarizeIncidentAsync(service, calls, ct, lease.Url);
                }
            }
            if (summary == null) return null;

            summary.IncidentId = incidentId;
            await _db.SaveIncidentSummaryAsync(summary);
            // As stored, with where its units are now.
            if ((await _db.GetIncidentSummariesAsync([incidentId]))?.GetValueOrDefault(incidentId) is { } stored) summary = stored;
            _logger.LogInformation("Incident {Id} summarized from {Count} call(s)", incidentId, summary.CallCount);
            OnSummaryReady?.Invoke(summary);
            return summary;
        }
        finally
        {
            _runLock.Release();
        }
    }

    /// <summary>One stored call as sent to the server, with its SRC and TG named from its channel's aliases.</summary>
    internal static IncidentSummaryCall ToCall(IncidentCallRow row, IReadOnlyList<RadioAlias> aliases)
    {
        var channel = aliases.Where(a => a.AlphaTag == row.AlphaTag && Math.Abs(a.Frequency - row.Frequency) < 0.0005).ToList();
        return new IncidentSummaryCall
        {
            Id = row.Id,
            Text = row.Transcription ?? string.Empty,
            Timestamp = row.Timestamp,
            SourceId = row.SourceID,
            SourceAlias = IncidentAnalysisService.AliasName(channel, "SRC", row.SourceID),
            TalkgroupId = row.TargetID,
            TalkgroupAlias = IncidentAnalysisService.AliasName(channel, "TG", row.TargetID),
            CallType = row.CallType,
            Summary = row.Summary,
            IncidentStatus = row.IncidentStatus,
            Address = row.Address ?? row.MatchedAddress ?? row.PlaceName,
            MatchedAddress = row.MatchedAddress,
        };
    }

    /// <summary>Cancels pending summaries.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        foreach (var timer in _pending.Values) timer.Cancel();
        _pending.Clear();
        // Not disposed: a summary already running may still read the token or release the lock.
        _cts.Cancel();
    }
}
