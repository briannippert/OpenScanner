using Microsoft.Extensions.Logging.Abstractions;
using OpenScanner.Server.Devices;
using OpenScanner.Server.Models;
using OpenScanner.Server.Services;
using Xunit;

namespace OpenScanner.Tests.Decoders;

/// <summary>
/// A real narrowband FM call (TestData/OffAir/nfm_ctcss1365_mdc8521, see its README) through
/// the production analog chain: channelizer, voice filter, squelch and MDC1200 decoder, exactly
/// as FastScan and hop mode run them.
/// </summary>
public class OffAirAnalogTests
{
    private const string Fixture = "nfm_ctcss1365_mdc8521";

    /// <summary>About 0.5 s of noise, the call (carrier up to carrier down), then 0.5 s of noise.</summary>
    private const double CallStart = 0.50, CallEnd = 6.06;

    private sealed record Run(short[] Audio, List<(double Time, int Samples)> Chunks, List<int?> SourceIds);

    private static Run Receive()
    {
        var channel = new Channel(OffAirFixtures.ChannelMhz, "Test", "Test") { Mode = "NFM" };
        using var pipeline = new ChannelPipeline(
            channel, OffAirFixtures.SampleRate, 48000, OffAirFixtures.CenterMhz, null,
            NullLogger.Instance, NullLoggerFactory.Instance, squelchDb: 10);

        var audio = new List<short>();
        var chunks = new List<(double, int)>();
        var sources = new List<int?>();
        double now = 0;
        pipeline.OnAudio += (_, pcm) =>
        {
            chunks.Add((now, pcm.Length / 2));
            for (int i = 0; i + 1 < pcm.Length; i += 2) audio.Add((short)(pcm[i] | (pcm[i + 1] << 8)));
        };
        pipeline.OnActivity += (_, src, _, _) => sources.Add(src);

        using var cts = new CancellationTokenSource();
        pipeline.Start(cts.Token);

        var iq = OffAirFixtures.ReadIq(Fixture);
        const int chunkBytes = 16384;
        for (int off = 0; off < iq.Length; off += chunkBytes)
        {
            int len = Math.Min(chunkBytes, iq.Length - off);
            now = (double)off / 2 / OffAirFixtures.SampleRate;
            pipeline.ProcessIQ(iq[off..(off + len)], len);
        }
        return new Run(audio.ToArray(), chunks, sources);
    }

    private static double Rms(ReadOnlySpan<short> x)
    {
        double sum = 0;
        foreach (var s in x) sum += (double)s * s;
        return Math.Sqrt(sum / Math.Max(1, x.Length)) / 32768.0;
    }

    private static double ToneDb(ReadOnlySpan<short> x, double hz)
    {
        double w = 2 * Math.PI * hz / 48000, c = 2 * Math.Cos(w), s1 = 0, s2 = 0;
        foreach (var v in x) { double s0 = v / 32768.0 + c * s1 - s2; s2 = s1; s1 = s0; }
        double power = s1 * s1 + s2 * s2 - c * s1 * s2;
        return 10 * Math.Log10(power / ((double)x.Length * x.Length / 4) + 1e-20);
    }

    /// <summary>
    /// The squelch passes the call and nothing else: no audio from the noise either side, and no
    /// burst of noise at either edge. Before the rework the end of every call carried 100-200 ms
    /// of full-level noise; the first version of the new squelch still let 3-7 ms through.
    /// </summary>
    [Fact]
    public void Call_IsPassed_WithoutNoiseAtEitherEdge()
    {
        var run = Receive();

        double callSeconds = run.Audio.Count(s => s != 0) / 48000.0;
        Assert.InRange(callSeconds, CallEnd - CallStart - 0.25, CallEnd - CallStart + 0.15);

        // Audio is delayed ~105 ms by the squelch, so it can only start after the carrier does.
        Assert.True(run.Chunks[0].Time >= CallStart - 0.05, $"audio started at {run.Chunks[0].Time:F2}s, before the carrier");

        // The edges are dead carrier (quiet) faded in and out, never a burst of noise.
        int first = Array.FindIndex(run.Audio, s => s != 0);
        int last = Array.FindLastIndex(run.Audio, s => s != 0);
        const int edge = 480; // 10 ms
        Assert.True(Rms(run.Audio.AsSpan(first, edge)) < 0.05, $"start edge rms {Rms(run.Audio.AsSpan(first, edge)):F3}");
        Assert.True(Rms(run.Audio.AsSpan(last - edge + 1, edge)) < 0.05, $"end edge rms {Rms(run.Audio.AsSpan(last - edge + 1, edge)):F3}");
    }

    /// <summary>The call's audio reads as voice, so a recording of it is kept.</summary>
    [Fact]
    public void Call_IsNotJudgedStatic()
    {
        var run = Receive();
        var pcm = new byte[run.Audio.Length * 2];
        Buffer.BlockCopy(run.Audio, 0, pcm, 0, pcm.Length);
        Assert.False(RecordingQuality.LooksLikeStaticOnly(pcm));
    }

    /// <summary>
    /// The radio's PTT ID decodes from the filtered, squelched audio. Through the unfiltered
    /// discriminator (the old feed), this call's ID didn't decode at all.
    /// </summary>
    [Fact]
    public void Mdc1200PttId_IsDecoded()
    {
        var run = Receive();
        Assert.Contains(0x8521, run.SourceIds);
    }

    /// <summary>The 136.5 Hz CTCSS tone is in the discriminator output but filtered well below the voice.</summary>
    [Fact]
    public void CtcssTone_IsFilteredOut()
    {
        var path = OffAirFixtures.WriteDiscriminatorFile(Fixture, "NFM");
        try
        {
            var bytes = File.ReadAllBytes(path);
            var raw = new short[bytes.Length / 2];
            Buffer.BlockCopy(bytes, 0, raw, 0, raw.Length * 2);
            var rawCall = raw.AsSpan((int)((CallStart + 0.5) * 48000), 4 * 48000);
            Assert.True(ToneDb(rawCall, 136.5) > -30, "fixture should carry a strong 136.5 Hz tone");
        }
        finally { File.Delete(path); }

        var run = Receive();
        var audible = run.Audio.Where(s => s != 0).ToArray();
        var call = audible.AsSpan(24000, 4 * 48000);
        double speechDb = 20 * Math.Log10(Rms(call));
        double toneDb = ToneDb(call, 136.5);
        Assert.True(speechDb - toneDb > 25, $"tone only {speechDb - toneDb:F1} dB below the voice");
    }
}
