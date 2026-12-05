namespace OpenScanner.Server.Services;

/// <summary>
/// Cheap checks on a finished recording's raw 48 kHz s16le audio, so that clips containing
/// nothing but static aren't saved, listed and sent off to be transcribed (where Whisper
/// "hears" words in noise).
/// </summary>
public static class RecordingQuality
{
    private const int FrameSamples = 960; // 20 ms at 48 kHz

    /// <summary>Frames quieter than this (about -60 dBFS) are silence, not static.</summary>
    private const double SilenceDb = -60;

    /// <summary>
    /// Speech rises and falls with every syllable, so its 20 ms frame levels spread over 10 dB
    /// or more. Static, and an open squelch on an empty channel, sit at one steady level with
    /// a spread of only a dB or two.
    /// </summary>
    public const double MinVoiceSpreadDb = 3.0;

    /// <summary>
    /// Whether the audio looks like steady noise rather than speech: its non-silent frames'
    /// levels barely vary. A clip with almost no non-silent audio counts as static too.
    /// </summary>
    public static bool LooksLikeStaticOnly(ReadOnlySpan<byte> pcm)
    {
        var levels = new List<double>();
        int frameBytes = FrameSamples * 2;
        for (int off = 0; off + frameBytes <= pcm.Length; off += frameBytes)
        {
            double sum = 0;
            for (int i = 0; i < frameBytes; i += 2)
            {
                double s = (short)(pcm[off + i] | (pcm[off + i + 1] << 8)) / 32768.0;
                sum += s * s;
            }
            double db = 10 * Math.Log10(sum / FrameSamples + 1e-12);
            if (db > SilenceDb) levels.Add(db);
        }

        if (levels.Count < 10) return true; // under 200 ms of anything audible

        // Spread as the gap between the loud and quiet ends, robust to a stray frame or two.
        levels.Sort();
        double p10 = levels[(int)(levels.Count * 0.10)];
        double p90 = levels[(int)(levels.Count * 0.90)];
        return p90 - p10 < MinVoiceSpreadDb;
    }
}
