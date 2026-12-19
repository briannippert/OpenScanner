using OpenScanner.Server.Devices;

namespace OpenScanner.Server.Trunking;

/// <summary>
/// Where to centre an SDR that follows a trunked system. Calls can only be followed inside the
/// captured window, and a system may spread over more than that, so cover the busiest part of it.
/// </summary>
internal static class TrunkWindow
{
    /// <summary>The widest capture, whatever the spread of the configured channels.</summary>
    public const int SampleRate = 2_400_000;

    /// <summary>How far from the centre a call can be received, leaving out the tuner's sloping edges.</summary>
    public const double HalfMHz = 1.15;

    public static bool Contains(double centreMHz, double frequencyMHz) =>
        Math.Abs(frequencyMHz - centreMHz) <= HalfMHz + ScanBanks.Epsilon;

    /// <summary>How many of the calls heard about so far a centre would cover.</summary>
    public static int Score(double centreMHz, IReadOnlyDictionary<double, int> calls) =>
        calls.Where(c => Contains(centreMHz, c.Key)).Sum(c => c.Value);

    /// <summary>The best centre that keeps every configured channel in the window.</summary>
    /// <param name="current">Kept unless another centre covers more calls.</param>
    /// <param name="channels">The configured channels' frequencies.</param>
    /// <param name="calls">How many calls each frequency has had.</param>
    public static double Centre(double current, IReadOnlyList<double> channels, IReadOnlyDictionary<double, int> calls)
    {
        double low = channels.Max() - HalfMHz, high = channels.Min() + HalfMHz;
        if (calls.Count == 0 || low > high) return current;

        double best = current;
        int bestScore = Score(current, calls);
        foreach (double edge in calls.Keys.SelectMany(f => new[] { f - HalfMHz, f + HalfMHz }).Append(low).Append(high))
        {
            double candidate = Math.Clamp(edge, low, high);
            int score = Score(candidate, calls);
            if (score > bestScore) (best, bestScore) = (candidate, score);
        }
        if (best == current) return current;

        // Away from the edges, and off the DC spike at the centre.
        var covered = calls.Keys.Where(f => Contains(best, f)).Concat(channels).ToList();
        double middle = (covered.Min() + covered.Max()) / 2;
        for (int step = 0; step <= 20; step++)
            foreach (double centre in new[] { middle + step * 0.005, middle - step * 0.005 })
                if (covered.All(f => Math.Abs(f - centre) > ScanBanks.DcGuardMHz && Contains(centre, f))) return centre;
        return best;
    }

    /// <summary>Whether moving is worth the second of reception it costs on every channel.</summary>
    public static bool IsWorthMoving(double current, double proposed, IReadOnlyDictionary<double, int> calls)
    {
        int now = Score(current, calls);
        return Score(proposed, calls) - now >= Math.Max(3, now / 4);
    }
}
