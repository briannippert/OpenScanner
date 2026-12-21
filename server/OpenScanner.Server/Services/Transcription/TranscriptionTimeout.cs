using OpenScanner.Server.Interfaces;

namespace OpenScanner.Server.Services;

/// <summary>
/// How long one call may take to transcribe before it is given up: the user's setting, otherwise
/// the <c>Transcription</c> config value, otherwise a default.
/// </summary>
internal static class TranscriptionTimeout
{
    internal const string LocalKey = "TranscriptionTimeoutSeconds";
    internal const string RemoteKey = "RemoteTranscriptionTimeoutSeconds";
    internal const int MinSeconds = 30;
    internal const int MaxSeconds = 3600;

    public static Task<TimeSpan> LocalAsync(IDatabase db, IConfiguration config) =>
        ReadAsync(db, LocalKey, config["Transcription:TimeoutSeconds"], 600);

    public static Task<TimeSpan> RemoteAsync(IDatabase db, IConfiguration config) =>
        ReadAsync(db, RemoteKey, config["Transcription:RemoteTimeoutSeconds"], 120);

    private static async Task<TimeSpan> ReadAsync(IDatabase db, string key, string? configured, int fallback)
    {
        if (int.TryParse(await db.GetSettingAsync(key), out var set))
            return TimeSpan.FromSeconds(Math.Clamp(set, MinSeconds, MaxSeconds));
        return TimeSpan.FromSeconds(int.TryParse(configured, out var c) && c > 0 ? c : fallback);
    }
}
