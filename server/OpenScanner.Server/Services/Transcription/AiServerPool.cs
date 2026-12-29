using System.Text.Json;
using OpenScanner.Server.Interfaces;

namespace OpenScanner.Server.Services;

/// <summary>The kinds of work an AI server does. Each has its own slots, as it uses its own model.</summary>
public enum AiWork { Transcription, Analysis }

/// <summary>
/// Shares work between the configured AI servers. The main server (<c>RemoteTranscriptionUrl</c>)
/// takes a call whenever it has a free slot; the rest go round robin to the extra servers
/// (<see cref="ExtraServersSetting"/>). A server that fails is rested for a short while.
/// </summary>
public sealed class AiServerPool
{
    /// <summary>The setting with the extra servers' URLs, as a JSON array of strings.</summary>
    public const string ExtraServersSetting = "ExtraAiServerUrls";

    /// <summary>How long a server that failed is passed over while another can do the work.</summary>
    internal static readonly TimeSpan RestTime = TimeSpan.FromSeconds(30);

    private readonly IDatabase _db;
    private readonly TimeProvider _time;

    // Guards everything below.
    private readonly object _lock = new();
    private readonly Dictionary<(AiWork, string), int> _inUse = new();
    private readonly Dictionary<(AiWork, string), DateTimeOffset> _restUntil = new();
    private readonly Dictionary<AiWork, int> _nextExtra = new();
    // Completed, and replaced, each time a slot is released.
    private TaskCompletionSource _released = NewSignal();

    public AiServerPool(IDatabase db, TimeProvider? time = null)
    {
        _db = db;
        _time = time ?? TimeProvider.System;
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The usable server URLs, the main one first.</summary>
    public async Task<IReadOnlyList<string>> GetUrlsAsync()
    {
        var main = await _db.GetSettingAsync("RemoteTranscriptionUrl");
        var extras = ParseExtraServers(await _db.GetSettingAsync(ExtraServersSetting));
        return extras.Prepend(main)
            .Select(u => u?.Trim().TrimEnd('/'))
            .Where(u => RemoteTranscriptionClient.IsHttpUrl(u))
            .Select(u => u!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>The entries of <see cref="ExtraServersSetting"/>, as entered; empty when it can't be read.</summary>
    internal static IReadOnlyList<string> ParseExtraServers(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<string?>>(json)?.OfType<string>().ToList() ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>
    /// Waits for a free slot on a server that <paramref name="supports"/> the work and is not in
    /// <paramref name="tried"/>. Dispose the lease to free the slot. Null when there is no such server.
    /// </summary>
    public async Task<Lease?> AcquireAsync(AiWork work, int slotsPerServer, Func<string, Task<bool>>? supports,
        IReadOnlySet<string> tried, CancellationToken ct = default)
    {
        while (true)
        {
            var servers = await GetUrlsAsync();
            var eligible = new HashSet<string>();
            foreach (var url in servers)
            {
                if (!tried.Contains(url) && (supports == null || await supports(url))) eligible.Add(url);
            }
            if (eligible.Count == 0) return null;

            Task released;
            lock (_lock)
            {
                if (Pick(work, slotsPerServer, servers, eligible) is { } picked)
                {
                    _inUse[(work, picked)] = _inUse.GetValueOrDefault((work, picked)) + 1;
                    return new Lease(this, work, picked);
                }
                released = _released.Task;
            }
            await released.WaitAsync(ct);
        }
    }

    // Call with _lock held.
    private string? Pick(AiWork work, int slots, IReadOnlyList<string> servers, HashSet<string> eligible)
    {
        var now = _time.GetUtcNow();
        bool Rested(string url) => !_restUntil.TryGetValue((work, url), out var until) || until <= now;
        // With every server resting, use them anyway: work must not stall.
        var anyRested = eligible.Any(Rested);
        bool Free(string url) => eligible.Contains(url) && (!anyRested || Rested(url))
            && _inUse.GetValueOrDefault((work, url)) < Math.Max(1, slots);

        if (Free(servers[0])) return servers[0];
        var extras = servers.Count - 1;
        for (var i = 0; i < extras; i++)
        {
            var index = (_nextExtra.GetValueOrDefault(work) + i) % extras;
            if (!Free(servers[index + 1])) continue;
            _nextExtra[work] = (index + 1) % extras;
            return servers[index + 1];
        }
        return null;
    }

    /// <summary>The server could not be reached or failed: pass it over for <see cref="RestTime"/>.</summary>
    public void ReportFailure(AiWork work, string url)
    {
        lock (_lock) _restUntil[(work, url)] = _time.GetUtcNow() + RestTime;
    }

    private void Release(AiWork work, string url)
    {
        TaskCompletionSource signal;
        lock (_lock)
        {
            if (--_inUse[(work, url)] <= 0) _inUse.Remove((work, url));
            signal = _released;
            _released = NewSignal();
        }
        signal.TrySetResult();
    }

    /// <summary>One slot on a server.</summary>
    public sealed class Lease : IDisposable
    {
        private readonly AiServerPool _pool;
        private readonly AiWork _work;
        private int _disposed;

        internal Lease(AiServerPool pool, AiWork work, string url)
        {
            _pool = pool;
            _work = work;
            Url = url;
        }

        /// <summary>The server's base URL, without a trailing slash.</summary>
        public string Url { get; }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) _pool.Release(_work, Url);
        }
    }
}
