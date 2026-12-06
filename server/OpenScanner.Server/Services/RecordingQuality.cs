namespace OpenScanner.Server.Services;

/// <summary>
/// Cheap checks on a finished recording's raw 48 kHz s16le audio, so that clips containing
/// nothing but static aren't saved, listed and sent off to be transcribed (where Whisper
/// "hears" words in noise).
/// </summary>
public static class RecordingQuality
{
    private const int FrameSamples = 960; // 20 ms at 48 kHz

    /// <summary>
    /// Levels are compared over windows of this many frames (100 ms). Syllables last longer
    /// than that, so speech keeps its full rise and fall; noise averages out and steadies.
    /// </summary>
    /// <remarks>
    /// It used to compare single 20 ms frames, and that stopped working once analog audio went
    /// through the voice filter: band-limited noise varies much more from one short frame to
    /// the next than white noise does. Off air, filtered static measured 3.1-3.6 dB of 20 ms
    /// spread, just over <see cref="MinVoiceSpreadDb"/>, and was kept. Over 100 ms the same clips
    /// measure 1.5-1.7 dB, and the least varied real speech recorded (a heavily limited call)
    /// still measures 4.2 dB.
    /// </remarks>
    private const int FramesPerWindow = 5;

    /// <summary>Frames quieter than this (about -60 dBFS) are silence, not static.</summary>
    private const double SilenceDb = -60;

    /// <summary>
    /// Speech rises and falls with every syllable, so its 100 ms window levels spread over 4 dB
    /// and usually far more. Static, and an open squelch on an empty channel, sit at one steady
    /// level with a spread under 2 dB.
    /// </summary>
    public const double MinVoiceSpreadDb = 3.0;

    /// <summary>
    /// Whether the audio looks like steady noise rather than speech: its non-silent 100 ms
    /// windows' levels barely vary. A clip with almost no non-silent audio counts as static too.
    /// </summary>
    public static bool LooksLikeStaticOnly(ReadOnlySpan<byte> pcm)
    {
        int frameBytes = FrameSamples * 2;
        int frames = pcm.Length / frameBytes;
        var power = new double[frames];
        int audibleFrames = 0;
        for (int f = 0; f < frames; f++)
        {
            int off = f * frameBytes;
            double sum = 0;
            for (int i = 0; i < frameBytes; i += 2)
            {
                double s = (short)(pcm[off + i] | (pcm[off + i + 1] << 8)) / 32768.0;
                sum += s * s;
            }
            power[f] = sum / FrameSamples;
            if (ToDb(power[f]) > SilenceDb) audibleFrames++;
        }

        if (audibleFrames < 10) return true; // under 200 ms of anything audible

        var levels = new List<double>();
        for (int w = 0; w + FramesPerWindow <= frames; w += FramesPerWindow)
        {
            double sum = 0;
            for (int f = w; f < w + FramesPerWindow; f++) sum += power[f];
            double db = ToDb(sum / FramesPerWindow);
            if (db > SilenceDb) levels.Add(db);
        }
        if (levels.Count < 2) return true;

        // Spread as the gap between the loud and quiet ends, robust to a stray window or two.
        levels.Sort();
        double p10 = levels[(int)(levels.Count * 0.10)];
        double p90 = levels[(int)(levels.Count * 0.90)];
        return p90 - p10 < MinVoiceSpreadDb;
    }

    private static double ToDb(double power) => 10 * Math.Log10(power + 1e-12);
}
