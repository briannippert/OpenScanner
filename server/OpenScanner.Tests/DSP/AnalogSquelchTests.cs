using OpenScanner.Server.Devices;
using OpenScanner.Server.DSP;
using Xunit;

namespace OpenScanner.Tests.DSP;

/// <summary>
/// Drives <see cref="AnalogSquelch"/> the way <see cref="ChannelPipeline"/> does: synthetic
/// wideband u8 IQ through the real channelizer and voice filter, then the squelch.
/// </summary>
public class AnalogSquelchTests
{
    private const int InputRate = 960_000;
    private const int OutputRate = 48_000;
    private const double OffsetHz = 100_000;
    private const double NoiseSigma = 10.0; // u8 units, per component

    /// <summary>A stretch of signal: a carrier at <paramref name="SnrDb"/> in-channel SNR, or none.</summary>
    private sealed record Segment(double Seconds, double? SnrDb, double NoiseScale = 1.0);

    private sealed class Run
    {
        public required short[] Output;
        public required bool[] OpenAtBlock;
        public required int[] SegmentStartOutput; // output-sample index where each segment starts
        public required int DelaySamples;
    }

    /// <summary>Carrier amplitude giving <paramref name="snrDb"/> over the noise inside a narrowband channel.</summary>
    private static double CarrierAmplitude(double snrDb)
    {
        // Noise power inside the ~13 kHz channel filter, from complex noise of NoiseSigma per component.
        double inChannelNoise = 2 * NoiseSigma * NoiseSigma * 13_000.0 / InputRate;
        return Math.Sqrt(inChannelNoise * Math.Pow(10, snrDb / 10));
    }

    private static Run Simulate(IReadOnlyList<Segment> segments, double thresholdDb = 10,
                                Action<AnalogSquelch, int>? onBlock = null, bool useQuieting = true,
                                bool calibrated = false)
    {
        var (cutoff, scaleRef) = ChannelPipeline.FilterProfile("NFM");
        var ch = new Channelizer(InputRate, OutputRate, OffsetHz, false, cutoff, scaleRef);
        var filter = ChannelPipeline.CreateAudioFilter("NFM", OutputRate)!;
        var squelch = new AnalogSquelch(OutputRate, thresholdDb, useQuieting,
            calibrated ? ChannelPipeline.NoiseReferenceDb(cutoff, scaleRef, OutputRate) - 2 : null);

        var rng = new Random(1234);
        double carrierPhase = 0, tonePhase = 0;
        const double toneHz = 1000, deviationHz = 2500;

        int chunkComplex = 32768;
        var iq = new byte[chunkComplex * 2];
        var audio = new byte[ch.MaxOutputBytes(iq.Length)];
        var power = new float[audio.Length / 2];
        var filtered = new byte[audio.Length];
        var gated = new byte[audio.Length];

        var output = new List<short>();
        var open = new List<bool>();
        var segStarts = new List<int>();

        foreach (var seg in segments)
        {
            segStarts.Add(output.Count);
            long total = (long)(seg.Seconds * InputRate);
            double amp = seg.SnrDb is double snr ? CarrierAmplitude(snr) : 0;
            double sigma = NoiseSigma * seg.NoiseScale;

            for (long done = 0; done < total; done += chunkComplex)
            {
                int n = (int)Math.Min(chunkComplex, total - done);
                for (int k = 0; k < n; k++)
                {
                    double inst = OffsetHz + deviationHz * Math.Sin(tonePhase);
                    tonePhase += 2 * Math.PI * toneHz / InputRate;
                    carrierPhase += 2 * Math.PI * inst / InputRate;
                    double i = 127.5 + amp * Math.Cos(carrierPhase) + sigma * Gaussian(rng);
                    double q = 127.5 + amp * Math.Sin(carrierPhase) + sigma * Gaussian(rng);
                    iq[2 * k] = (byte)Math.Clamp(Math.Round(i), 0, 255);
                    iq[2 * k + 1] = (byte)Math.Clamp(Math.Round(q), 0, 255);
                }
                if (tonePhase > 1e6) tonePhase %= 2 * Math.PI;
                if (carrierPhase > 1e6) carrierPhase %= 2 * Math.PI;

                int bytes = ch.ProcessIQ(iq, n * 2, audio, power);
                Buffer.BlockCopy(audio, 0, filtered, 0, bytes);
                filter.Process(filtered, bytes);
                int samples = bytes / 2;
                int blockSamples = OutputRate * AnalogSquelch.BlockMs / 1000;
                // Feed in block-sized pieces so the open state can be sampled per block.
                for (int off = 0; off < samples; off += blockSamples)
                {
                    int len = Math.Min(blockSamples, samples - off);
                    squelch.Process(power.AsSpan(off), audio.AsSpan(2 * off), filtered.AsSpan(2 * off),
                                    gated.AsSpan(2 * off), len);
                    open.Add(squelch.IsOpen);
                    onBlock?.Invoke(squelch, open.Count);
                }
                for (int s = 0; s < samples; s++)
                    output.Add((short)(gated[2 * s] | (gated[2 * s + 1] << 8)));
            }
        }

        return new Run
        {
            Output = output.ToArray(),
            OpenAtBlock = open.ToArray(),
            SegmentStartOutput = segStarts.ToArray(),
            DelaySamples = squelch.DelaySamples,
        };
    }

    private static double Gaussian(Random rng)
    {
        double u1 = 1.0 - rng.NextDouble(), u2 = rng.NextDouble();
        return Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
    }

    private static int BlockOf(int outputSample) => outputSample / (OutputRate * AnalogSquelch.BlockMs / 1000);

    [Fact]
    public void LongWeakTransmission_IsNotSquelchedMidway()
    {
        // The old estimator dragged its floor up into a 15 dB carrier in ~3 s and chopped it.
        var run = Simulate(new[]
        {
            new Segment(1.0, null),
            new Segment(12.0, 15),
            new Segment(0.5, null),
        });

        int carrierStart = BlockOf(run.SegmentStartOutput[1]);
        int carrierEnd = BlockOf(run.SegmentStartOutput[2]);

        int firstOpen = Array.IndexOf(run.OpenAtBlock, true, carrierStart);
        Assert.True(firstOpen >= 0 && firstOpen - carrierStart < 10,
            $"Opened {firstOpen - carrierStart} blocks after the carrier started");

        for (int b = firstOpen; b < carrierEnd; b++)
            Assert.True(run.OpenAtBlock[b], $"Squelch closed mid-carrier at {b * AnalogSquelch.BlockMs} ms");
    }

    [Fact]
    public void CarrierDrop_LetsAlmostNoNoiseThrough()
    {
        var run = Simulate(new[]
        {
            new Segment(1.0, null),
            new Segment(2.0, 25),
            new Segment(1.0, null),
        });

        // Output sample k carries input sample k - DelaySamples.
        int carrierEndOut = run.SegmentStartOutput[2] + run.DelaySamples;

        // The transmission itself came through: nearly all of the carrier's audio is audible.
        int carrierStartOut = run.SegmentStartOutput[1] + run.DelaySamples;
        int audibleDuring = run.Output[carrierStartOut..carrierEndOut].Count(s => s != 0);
        Assert.True(audibleDuring > 0.95 * (carrierEndOut - carrierStartOut),
            $"Only {audibleDuring} of {carrierEndOut - carrierStartOut} carrier samples audible");

        int lastAudible = -1;
        for (int k = carrierEndOut; k < run.Output.Length; k++)
            if (run.Output[k] != 0) lastAudible = k;

        double tailMs = Math.Max(0, lastAudible - carrierEndOut) * 1000.0 / OutputRate;
        Assert.True(tailMs < 12, $"{tailMs:F1} ms of audio after the carrier dropped");
    }

    [Fact]
    public void NoiseOnly_NeverOpens_EvenWhenTheNoiseFloorJumps()
    {
        // Broadband interference raises in-channel power by 12 dB without any carrier. Power
        // alone (threshold 10 dB) would open on it; the discriminator never quiets, so this must not.
        var run = Simulate(new[]
        {
            new Segment(1.5, null),
            new Segment(2.0, null, NoiseScale: 4.0),
        });

        Assert.DoesNotContain(true, run.OpenAtBlock);
        Assert.All(run.Output, s => Assert.Equal(0, s));
    }

    [Fact]
    public void NoiseFloorJump_WouldOpenAPowerOnlySquelch()
    {
        // Control for the test above: the scenario really does fool a power-only squelch.
        var run = Simulate(new[]
        {
            new Segment(1.5, null),
            new Segment(2.0, null, NoiseScale: 4.0),
        }, useQuieting: false);

        Assert.Contains(true, run.OpenAtBlock);
    }

    [Fact]
    public void ThresholdChange_TakesEffectLive()
    {
        // Raised far above the signal right after start: a 15 dB carrier must never open it.
        var run = Simulate(new[]
        {
            new Segment(0.5, null),
            new Segment(1.5, 15),
        }, thresholdDb: 10, onBlock: (sq, _) => sq.ThresholdDb = 40);

        Assert.DoesNotContain(true, run.OpenAtBlock);
    }

    [Fact]
    public void Hysteresis_RidesThroughDipsBelowTheOpenThreshold()
    {
        // Alternating 13 dB and 8.5 dB: below the 10 dB open threshold but above the 7 dB close one.
        var segments = new List<Segment> { new(1.0, null), new(0.3, 13) };
        for (int i = 0; i < 10; i++) { segments.Add(new(0.08, 8.5)); segments.Add(new(0.08, 13)); }
        segments.Add(new(0.5, null));
        var run = Simulate(segments);

        int firstOpen = Array.IndexOf(run.OpenAtBlock, true);
        int fadingEnd = BlockOf(run.SegmentStartOutput[^1]);
        Assert.True(firstOpen >= 0);
        for (int b = firstOpen; b < fadingEnd; b++)
            Assert.True(run.OpenAtBlock[b], $"Chattered closed at {b * AnalogSquelch.BlockMs} ms");
    }

    [Fact]
    public void CalibratedNoiseReference_MatchesTheRealCaptureChain()
    {
        // Pure noise through the full 960 kS/s chain, measured the way the squelch measures it.
        var (cutoff, scaleRef) = ChannelPipeline.FilterProfile("NFM");
        var ch = new Channelizer(InputRate, OutputRate, OffsetHz, false, cutoff, scaleRef);
        var rng = new Random(99);
        var iq = new byte[InputRate]; // 0.5 s
        for (int i = 0; i < iq.Length; i++)
            iq[i] = (byte)Math.Clamp(Math.Round(127.5 + NoiseSigma * Gaussian(rng)), 0, 255);
        var pcm = new byte[ch.MaxOutputBytes(iq.Length)];
        int n = ch.ProcessIQ(iq, iq.Length, pcm);
        double measured = AnalogSquelch.DiscriminatorNoiseDb(pcm.AsSpan(0, n), OutputRate, skipSamples: OutputRate / 20);

        double calibrated = ChannelPipeline.NoiseReferenceDb(cutoff, scaleRef, OutputRate);
        Assert.InRange(calibrated - measured, -1.5, 1.5);
    }

    [Fact]
    public void CarrierPresentFromTheStart_OpensAndClosesCleanly()
    {
        // Hop mode: the decoder starts because a signal was detected, so the very first block
        // is already carrier. The floor can't be learned from it; quieting must open the squelch.
        var run = Simulate(new[]
        {
            new Segment(2.0, 20),
            new Segment(1.0, null),
            new Segment(1.0, 20),
            new Segment(0.5, null),
        }, calibrated: true);

        Assert.True(Array.IndexOf(run.OpenAtBlock, true) is >= 0 and < 20, "Didn't open on the initial carrier");
        Assert.False(run.OpenAtBlock[BlockOf(run.SegmentStartOutput[1]) + 60], "Stayed open after the carrier ended");
        // The second transmission, after the floor has been learned from the gap, opens too.
        int second = BlockOf(run.SegmentStartOutput[2]);
        Assert.Contains(true, run.OpenAtBlock[second..BlockOf(run.SegmentStartOutput[3])]);
    }
}
