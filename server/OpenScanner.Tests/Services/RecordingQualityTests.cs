using OpenScanner.Server.Services;
using Xunit;

namespace OpenScanner.Tests.Services;

public class RecordingQualityTests
{
    private static byte[] Pcm(double seconds, Func<double, double> sample)
    {
        int n = (int)(seconds * 48000);
        var b = new byte[n * 2];
        for (int i = 0; i < n; i++)
        {
            short s = (short)Math.Clamp(sample(i / 48000.0) * 32767, short.MinValue, short.MaxValue);
            b[2 * i] = (byte)s; b[2 * i + 1] = (byte)(s >> 8);
        }
        return b;
    }

    [Fact]
    public void SteadyNoise_IsStatic()
    {
        var rng = new Random(1);
        Assert.True(RecordingQuality.LooksLikeStaticOnly(Pcm(3, _ => 0.3 * (rng.NextDouble() * 2 - 1))));
    }

    private static byte[] Recording(string file) =>
        ToneDetectorTests.DecodeWithFfmpeg(Path.Combine(AppContext.BaseDirectory, "TestData", file));

    /// <summary>
    /// Real NFM recordings of static that were kept and sent for transcription (December 2026):
    /// an empty channel whose squelch opened on noise from a strong P25 transmitter elsewhere in
    /// the dongle's band. After the voice filter, their 20 ms frame levels spread 3.1-3.6 dB,
    /// just enough to pass the old 20 ms test.
    /// </summary>
    [Theory]
    [InlineData("nfm_static_overload_a.mp3")] // 12.9 s
    [InlineData("nfm_static_overload_b.mp3")] // 1.9 s
    public void RealVoiceFilteredStatic_IsStatic(string file)
    {
        Assert.True(RecordingQuality.LooksLikeStaticOnly(Recording(file)));
    }

    /// <summary>Real NFM speech, which must be kept.</summary>
    [Theory]
    [InlineData("nfm_voice_filtered.mp3")] // through the current voice filter and squelch
    [InlineData("nfm_voice_limited.mp3")]  // older chain, heavily limited: the least varied speech on record
    public void RealSpeech_IsNotStatic(string file)
    {
        Assert.False(RecordingQuality.LooksLikeStaticOnly(Recording(file)));
    }

    /// <summary>A clip with under 200 ms of anything above silence is a squelch blip, not a call.</summary>
    [Fact]
    public void BriefBlip_IsStatic()
    {
        var rng = new Random(5);
        Assert.True(RecordingQuality.LooksLikeStaticOnly(
            Pcm(2, t => t < 0.15 ? 0.3 * (rng.NextDouble() * 2 - 1) : 0)));
    }

    [Fact]
    public void Silence_IsStatic()
    {
        Assert.True(RecordingQuality.LooksLikeStaticOnly(Pcm(3, _ => 0)));
    }

    /// <summary>Speech-like: a voice-band tone whose level rises and falls with ~4 Hz syllables, plus pauses.</summary>
    [Fact]
    public void SyllabicAudio_IsNotStatic()
    {
        var rng = new Random(2);
        var speech = Pcm(3, t =>
        {
            double syllable = Math.Max(0, Math.Sin(2 * Math.PI * 4 * t));
            return 0.4 * syllable * Math.Sin(2 * Math.PI * 600 * t) + 0.002 * (rng.NextDouble() * 2 - 1);
        });
        Assert.False(RecordingQuality.LooksLikeStaticOnly(speech));
    }

    [Fact]
    public void SpeechOverAHissFloor_IsNotStatic()
    {
        // A weak signal: speech peaks well above a constant hiss floor.
        var rng = new Random(3);
        var audio = Pcm(3, t =>
        {
            double syllable = Math.Max(0, Math.Sin(2 * Math.PI * 3.5 * t));
            return 0.3 * syllable * Math.Sin(2 * Math.PI * 800 * t) + 0.03 * (rng.NextDouble() * 2 - 1);
        });
        Assert.False(RecordingQuality.LooksLikeStaticOnly(audio));
    }
}
