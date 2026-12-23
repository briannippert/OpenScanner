using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using OpenScanner.Server.Decoders;
using OpenScanner.Server.Devices;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;
using Xunit;

namespace OpenScanner.Tests.Decoders;

/// <summary>
/// Real off-air P25 and DMR calls (TestData/OffAir, see its README) run through the actual
/// FastScan path: <see cref="ChannelPipeline"/> -> Channelizer -> dsd-fme -> decoder parser.
///
/// The end-to-end tests need dsd-fme and ffmpeg. CI builds both, so there a missing dsd-fme is
/// a failure; on a dev machine without it those tests return early. The log-replay tests
/// need nothing and always run.
///
/// Calls are played in real time, so the tests mostly wait. xunit runs classes in parallel but not
/// the tests in one, which is why they are spread over several classes. Keep "OffAirDecodeTests" in
/// the names: the desktop workflows select the tests by it.
/// </summary>
public abstract class OffAirDecodeTests
{
    protected const double ChannelMhz = OffAirFixtures.ChannelMhz;
    protected const string P25Fixture = OffAirFixtures.P25;
    protected const string DmrFixture = OffAirFixtures.Dmr;
    protected const int SourceId = OffAirFixtures.SourceId;

    /// <summary>
    /// The share of 40 ms frames with a clear pitch (80-400 Hz). Speech has sustained vowels;
    /// the vocoder fed wrongly decrypted bits changes pitch every frame and rarely repeats.
    /// </summary>
    protected static double VoicedFraction(byte[] pcm)
    {
        const int frame = 1920;
        var x = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(pcm);
        int voiced = 0, total = 0;
        for (int start = 0; start + frame <= x.Length; start += frame)
        {
            var f = x.Slice(start, frame);
            double energy = 0;
            foreach (var s in f) energy += (double)s * s;
            if (Math.Sqrt(energy / frame) < 300) continue;
            total++;
            for (int lag = 120; lag < 600; lag += 4)
            {
                double xy = 0, xx = 0, yy = 0;
                for (int i = lag; i < frame; i++)
                {
                    xy += (double)f[i] * f[i - lag];
                    xx += (double)f[i] * f[i];
                    yy += (double)f[i - lag] * f[i - lag];
                }
                if (xy > 0.8 * Math.Sqrt(xx * yy)) { voiced++; break; }
            }
        }
        return total == 0 ? 0 : (double)voiced / total;
    }

    // ---- Harness ----

    protected sealed record PipelineResult(
        List<(int? Src, int? Tgt, string? Tone)> Activity, List<string> Metadata, double AudioSeconds, double LoudSeconds,
        List<string> Encrypted, byte[] Pcm)
    {
        /// <summary>dsd-fme only emits audio for decoded voice frames; pauses between words are quiet.</summary>
        public void AssertVoice(double minAudioSeconds, double minLoudSeconds = 1.0)
        {
            Assert.True(AudioSeconds >= minAudioSeconds, $"only {AudioSeconds:F1}s of decoded audio");
            Assert.True(LoudSeconds >= minLoudSeconds, $"audio is near-silent ({LoudSeconds:F1}s above the silence floor)");
        }
    }

    protected static Channel DmrChannel(int? cc, int? tg) => new()
    {
        Frequency = ChannelMhz, Mode = "DMR", AlphaTag = "DMR", DmrSlot = 1, DmrColorCode = cc, DmrTalkgroup = tg,
    };

    protected static async Task<PipelineResult> RunPipeline(string fixture, Channel channel, byte[]? iq = null)
    {
        iq ??= OffAirFixtures.ReadIq(fixture);

        var activity = new List<(int?, int?, string?)>();
        var metadata = new List<string>();
        var encrypted = new List<string>();
        var pcm = new MemoryStream();
        long audioBytes = 0, loudBytes = 0;
        var gate = new object();
        var lastEvent = Stopwatch.StartNew();
        var started = new TaskCompletionSource();

        using var pipeline = new ChannelPipeline(
            channel, OffAirFixtures.SampleRate, 48000, OffAirFixtures.CenterMhz, new Factory(), NullLogger.Instance, NullLoggerFactory.Instance);

        pipeline.OnMetadata += (_, line) =>
        {
            lock (gate) { metadata.Add(Ansi.Replace(line, "")); lastEvent.Restart(); }
            started.TrySetResult();
        };
        pipeline.OnActivity += (_, s, t, tone) => { lock (gate) { activity.Add((s, t, tone)); lastEvent.Restart(); } };
        pipeline.OnEncrypted += (_, label) => { lock (gate) { encrypted.Add(label); lastEvent.Restart(); } };
        pipeline.OnAudio += (_, chunk) =>
        {
            bool loud = OffAirFixtures.IsLoud(chunk);
            lock (gate) { pcm.Write(chunk); audioBytes += chunk.Length; if (loud) loudBytes += chunk.Length; lastEvent.Restart(); }
        };

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        pipeline.Start(cts.Token);

        // The decoder process starts asynchronously and input fed before it is up is dropped;
        // dsd-fme's start-up banner on stderr says it is reading.
        await started.Task.WaitAsync(TimeSpan.FromSeconds(15));

        const int chunkBytes = 16384;
        for (int off = 0; off < iq.Length; off += chunkBytes)
        {
            int len = Math.Min(chunkBytes, iq.Length - off);
            pipeline.ProcessIQ(iq[off..(off + len)], len);
            // A burst can overflow the live decoder’s bounded stdin queue and drop part of the call.
            await Task.Delay(TimeSpan.FromSeconds(len / (2.0 * OffAirFixtures.SampleRate)), cts.Token);
        }

        // dsd-fme keeps waiting for input, so wait until its output goes quiet.
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < TimeSpan.FromSeconds(30))
        {
            await Task.Delay(200);
            lock (gate) if (lastEvent.Elapsed > TimeSpan.FromSeconds(2)) break;
        }

        lock (gate)
            return new PipelineResult([.. activity], [.. metadata], audioBytes / 96000.0, loudBytes / 96000.0, [.. encrypted], pcm.ToArray());
    }

    private sealed class Factory : IDecoderFactory
    {
        public IDecoder GetDecoder(string? mode) => mode switch
        {
            "P25" => new P25(NullLogger<P25>.Instance),
            "DMR" => new DMR(NullLogger<DMR>.Instance),
            _ => throw new ArgumentException(mode),
        };
    }

    private static readonly Regex Ansi = new(@"\x1B\[[0-9;]*[A-Za-z]", RegexOptions.Compiled);

    protected static string Describe(IEnumerable<(int? Src, int? Tgt, string? Tone)> hits) =>
        string.Join(", ", hits.GroupBy(h => h).Select(g => $"{g.Key.Src}/{g.Key.Tgt}/{g.Key.Tone}x{g.Count()}"));
}

/// <summary>P25 Phase 1 calls.</summary>
public class P25OffAirDecodeTests : OffAirDecodeTests
{
    [Theory]
    [InlineData(null, false)]
    [InlineData("auto", false)]
    [InlineData("lsm", true)]
    [InlineData("auto", true)]
    [InlineData(null, false, "p25-narrow")]
    [InlineData("auto", true, "p25-narrow")]
    public async Task P25_DecodesTalkgroupSourceNacAndVoice(string? demodulation, bool simulcast, string? bandwidth = null)
    {
        if (!OffAirFixtures.DecoderToolsAvailable()) return;

        var r = await RunPipeline(P25Fixture, new Channel
        {
            Frequency = ChannelMhz, Mode = "P25", AlphaTag = "P25", P25Demodulation = demodulation, Bandwidth = bandwidth
        }, simulcast ? SimulcastFixture.Generate() : null);

        Assert.Contains(r.Metadata, l => l.Contains("NAC/CC: 113"));
        Assert.Contains(r.Metadata, l => l.Contains("TDU"));
        Assert.True(r.Activity.Count(a => a.Src == SourceId && a.Tgt == 1) >= 5,
            $"expected repeated Group 1 / Source {SourceId} activity, got: {Describe(r.Activity)}");
        Assert.DoesNotContain(r.Activity, a => a.Tone == "EMRG");
        r.AssertVoice(3.0); // 10 LDU1/LDU2 pairs = 3.6 s of voice
    }

    [Fact]
    public void P25Log_ParsesGroupAndSource()
    {
        var p25 = new P25(NullLogger<P25>.Instance);
        var hits = new List<(int? Src, int? Tgt, string? Tone)>();
        p25.OnActivity += (s, t, tone) => hits.Add((s, t, tone));

        foreach (var line in OffAirFixtures.ReadLog(P25Fixture)) p25.ParseLine(line);

        Assert.True(hits.Count(h => h.Src == SourceId && h.Tgt == 1) >= 5, Describe(hits));
        Assert.DoesNotContain(hits, h => h.Tone == "EMRG");
    }
}

/// <summary>DMR calls and their filters.</summary>
public class DmrOffAirDecodeTests : OffAirDecodeTests
{
    [Fact]
    public async Task DmrSimplex_DecodesTalkgroupSourceColorCodeAndVoice()
    {
        if (!OffAirFixtures.DecoderToolsAvailable()) return;

        var r = await RunPipeline(DmrFixture, DmrChannel(cc: 9, tg: 763901));

        Assert.Contains(r.Metadata, l => l.Contains("MS/DM") && l.Contains("Color Code=09"));
        Assert.Contains(r.Metadata, l => l.Contains("TLC"));
        Assert.True(r.Activity.Count(a => a.Src == SourceId && a.Tgt == 763901) >= 5,
            $"expected repeated TG 763901 / SRC {SourceId} activity, got: {Describe(r.Activity)}");
        // Bit errors occasionally pass dsd-fme's checks with a wrong talkgroup; the filter
        // must keep those out.
        Assert.All(r.Activity, a => Assert.True(a.Tgt is null or 763901, $"leaked TG {a.Tgt}"));
        r.AssertVoice(3.5); // 12 voice superframes = 4.3 s of voice
    }

    [Theory]
    [InlineData(3, null)]      // co-channel user on another color code
    [InlineData(null, 1)]      // another talkgroup
    public async Task DmrSimplex_OtherColorCodeOrTalkgroup_RaisesNoActivity(int? cc, int? tg)
    {
        if (!OffAirFixtures.DecoderToolsAvailable()) return;

        var r = await RunPipeline(DmrFixture, DmrChannel(cc, tg));

        // The call was decoded — just filtered out.
        Assert.Contains(r.Metadata, l => l.Contains("TGT=763901"));
        Assert.Empty(r.Activity);
    }

    /// <summary>
    /// Run over logs from two dsd-fme builds: 719d970 prints the voice header (with the
    /// talkgroup) before the first voice burst, d6b64f3 (Nov 2026, what CI builds) does not.
    /// </summary>
    [Theory]
    [InlineData(1, 9, 763901, true, null)]
    [InlineData(null, null, null, true, null)]
    [InlineData(2, null, null, false, null)]      // simplex is always slot 1
    [InlineData(1, 3, null, false, null)]
    [InlineData(1, null, 1, false, null)]
    [InlineData(1, 9, 763901, true, "d6b64f3")]
    [InlineData(null, null, null, true, "d6b64f3")]
    [InlineData(2, null, null, false, "d6b64f3")]
    [InlineData(1, 3, null, false, "d6b64f3")]
    [InlineData(1, null, 1, false, "d6b64f3")]
    public void DmrLog_FiltersBySlotColorCodeAndTalkgroup(int? slot, int? cc, int? tg, bool expectCall, string? build)
    {
        var dmr = new DMR(NullLogger<DMR>.Instance);
        dmr.SetChannel(new Channel { Mode = "DMR", DmrSlot = slot, DmrColorCode = cc, DmrTalkgroup = tg });
        var hits = new List<(int? Src, int? Tgt, string? Tone)>();
        dmr.OnActivity += (s, t, tone) => hits.Add((s, t, tone));

        foreach (var line in OffAirFixtures.ReadLog(DmrFixture, build)) dmr.ParseLine(line);

        if (expectCall)
            Assert.True(hits.Count(h => h.Src == SourceId && h.Tgt == 763901) >= 5, Describe(hits));
        else
            Assert.Empty(hits);
    }
}

/// <summary>Encrypted calls, and clear ones on channels that have keys.</summary>
public class KeyedOffAirDecodeTests : OffAirDecodeTests
{
    /// <summary>
    /// Keys on the channel must not affect clear calls. Also runs dsd-fme's real key loading, and
    /// checks the keys it prints when it does are redacted.
    /// </summary>
    [Theory]
    [InlineData(P25Fixture, "P25", "aes256")]
    [InlineData(DmrFixture, "DMR", "aes256")]
    [InlineData(DmrFixture, "DMR", "basic")]
    public async Task ClearCalls_StillDecodeWithKeysLoaded(string fixture, string mode, string type)
    {
        if (!OffAirFixtures.DecoderToolsAvailable()) return;

        const string part = "A1B2C3D4E5F60718";
        var channel = mode == "DMR" ? DmrChannel(cc: 9, tg: 763901) : new Channel { Frequency = ChannelMhz, Mode = mode, AlphaTag = mode };
        channel.EncryptionKeys = type == "basic"
            ? [new ChannelKey { Type = type, Secret = "77" }]
            : [new ChannelKey { Type = type, KeyId = 0x12, Secret = string.Concat(Enumerable.Repeat(part, 4)) }];

        var r = await RunPipeline(fixture, channel);

        if (type != "basic") Assert.Contains(r.Metadata, l => l.Contains("Key [0012] [redacted]"));
        Assert.DoesNotContain(r.Metadata, l => l.Contains(part));
        Assert.Contains(r.Activity, a => a.Src == SourceId);
        r.AssertVoice(3.0);
    }

    /// <summary>
    /// A real AES-256 call. With its key it comes out as speech; with another key of the same type
    /// and ID dsd-fme still makes sound, so the two are compared to show that this one decrypted.
    /// </summary>
    [Fact]
    public async Task EncryptedDmr_WithItsKey_IsSpeech()
    {
        if (!OffAirFixtures.DecoderToolsAvailable()) return;

        var r = await RunPipeline(OffAirFixtures.DmrEncrypted, EncryptedChannel(OffAirFixtures.DmrEncryptedKeyId, OffAirFixtures.DmrEncryptedKey));
        var wrongKey = new string(OffAirFixtures.DmrEncryptedKey.Reverse().ToArray());
        var noise = await RunPipeline(OffAirFixtures.DmrEncrypted, EncryptedChannel(OffAirFixtures.DmrEncryptedKeyId, wrongKey));

        Assert.Empty(r.Encrypted);
        Assert.Contains(r.Activity, a => a.Src == OffAirFixtures.DmrEncryptedSourceId && a.Tgt == OffAirFixtures.DmrTalkgroup);
        r.AssertVoice(5.0);
        double speech = VoicedFraction(r.Pcm), other = VoicedFraction(noise.Pcm);
        Assert.True(speech > 2 * other, $"voiced frames: {speech:P0} with the key, {other:P0} with a wrong one");
        Assert.All(OffAirFixtures.DmrEncryptedKey.Chunk(16), part => Assert.DoesNotContain(r.Metadata, l => l.Contains(new string(part))));
    }

    [Theory]
    [InlineData(OffAirFixtures.DmrEncryptedKeyId + 1)] // the right key under another ID
    [InlineData(null)]
    public async Task EncryptedDmr_WithoutItsKey_IsReportedAndSilent(int? keyId)
    {
        if (!OffAirFixtures.DecoderToolsAvailable()) return;

        var r = await RunPipeline(OffAirFixtures.DmrEncrypted, EncryptedChannel(keyId, OffAirFixtures.DmrEncryptedKey));

        Assert.Contains("AES-256, key ID 2", r.Encrypted);
        Assert.Empty(r.Activity);
        Assert.Equal(0, r.AudioSeconds);
    }

    private static Channel EncryptedChannel(int? keyId, string key)
    {
        var channel = DmrChannel(cc: 9, tg: OffAirFixtures.DmrTalkgroup);
        if (keyId is int id) channel.EncryptionKeys = [new ChannelKey { Type = "aes256", KeyId = id, Secret = key }];
        return channel;
    }
}
