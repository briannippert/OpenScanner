using OpenScanner.Server.Audio;
using Xunit;

namespace OpenScanner.Tests.Audio;

public class AudioMixerTests : IDisposable
{
    private long _now;
    private readonly AudioMixer _mixer;

    public AudioMixerTests() => _mixer = new AudioMixer(() => _now, runClock: false);

    public void Dispose() => _mixer.Dispose();

    /// <summary>Defaults to 40 ms: exactly the prebuffer, so one enqueue plays at once.</summary>
    private static byte[] Mono(short value, int samples = AudioMixer.PrebufferMs * 48)
    {
        var b = new byte[samples * 2];
        for (int i = 0; i < samples; i++) { b[i * 2] = (byte)(value & 0xFF); b[i * 2 + 1] = (byte)(value >> 8); }
        return b;
    }

    private static (short L, short R) First(AudioChunk? mixed) => First(mixed!.Value);

    private static (short L, short R) First(AudioChunk chunk) =>
        ((short)(chunk.Pcm[0] | (chunk.Pcm[1] << 8)), (short)(chunk.Pcm[2] | (chunk.Pcm[3] << 8)));

    private AudioChunk? MixOnce()
    {
        AudioChunk? got = null;
        void Handler(AudioChunk c) => got = c;
        _mixer.OnAudio += Handler;
        _mixer.Tick();
        _mixer.OnAudio -= Handler;
        return got;
    }

    [Fact]
    public void MutingDropsOnlyTheSelectedQueueAndUnmuteResumesWithoutReopening()
    {
        _mixer.Open(155);
        _mixer.Open(156);
        _mixer.Enqueue(155, Mono(100));
        _mixer.Enqueue(156, Mono(200));
        _mixer.ApplyMutes(new([], [], [155], []));
        _mixer.Enqueue(155, Mono(300));
        Assert.Equal(0, _mixer.QueuedSamples(155));
        Assert.True(_mixer.QueuedSamples(156) > 0);
        Assert.NotNull(MixOnce());
        _mixer.ApplyMutes(new([], [], [], []));
        _mixer.Enqueue(155, Mono(400));
        Assert.True(_mixer.QueuedSamples(155) > 0);
    }

    [Fact]
    public void OnlySoloedChannelsAreAlsoEmittedAlone_UnpannedAndWithoutChangingTheMix()
    {
        _mixer.SetLayout([155, 156]);
        _mixer.Open(155);
        _mixer.Open(156);
        var alone = new List<(SoloChannel Channel, AudioChunk Chunk)>();
        _mixer.OnChannelAudio += (channel, chunk) => alone.Add((channel, chunk));

        // The radio's copy of 156 is not the SDR's.
        _mixer.SetSoloed([SoloChannel.Of("SDR", 155), SoloChannel.Of("DM1701", 156)]);
        _mixer.Enqueue(155, Mono(100));
        _mixer.Enqueue(156, Mono(200));
        Assert.Equal((100, 200), First(MixOnce()));
        var (channel, chunk) = Assert.Single(alone);
        Assert.Equal(SoloChannel.Of("SDR", 155), channel);
        Assert.Equal(1, chunk.Channels);
        Assert.Equal((100, 100), First(chunk));

        alone.Clear();
        _mixer.SetSoloed([]);
        Assert.NotNull(MixOnce());
        Assert.Empty(alone);
    }

    [Fact]
    public void SoloingATrunkedSystem_PlaysAllItsCallsTogether()
    {
        // Two Phase 2 slots of one frequency, which differ by a fraction of a hertz, and another channel.
        _mixer.Open(852.1, system: 851.5);
        _mixer.Open(852.1 + 1e-7, system: 851.5);
        _mixer.Open(155);
        var alone = new List<(SoloChannel Channel, AudioChunk Chunk)>();
        _mixer.OnChannelAudio += (channel, chunk) => alone.Add((channel, chunk));
        _mixer.SetSoloed([SoloChannel.Of("SDR", 851.5)]);
        _mixer.Enqueue(852.1, Mono(100));
        _mixer.Enqueue(852.1 + 1e-7, Mono(20));
        _mixer.Enqueue(155, Mono(3));
        Assert.Equal((123, 123), First(MixOnce()));
        var (channel, chunk) = Assert.Single(alone);
        Assert.Equal(SoloChannel.Of("SDR", 851.5), channel);
        Assert.Equal((120, 120), First(chunk));
    }

    [Fact]
    public void SoloingAMutedChannel_StaysSilent()
    {
        _mixer.Open(155);
        int alone = 0;
        _mixer.OnChannelAudio += (_, _) => alone++;
        _mixer.SetSoloed([SoloChannel.Of("SDR", 155)]);
        _mixer.ApplyMutes(new([], [], [155], []));
        _mixer.Enqueue(155, Mono(100));
        Assert.Null(MixOnce());
        Assert.Equal(0, alone);
    }

    [Fact]
    public void ChangingLayoutMovesQueuedAudioAndPreservesFrequencyOrder()
    {
        _mixer.SetLayout([4, 1, 2, 3, 2]);
        _mixer.Open(2);
        _mixer.Enqueue(2, Mono(1000));
        _mixer.SetStereoLayout("alternate");
        Assert.Equal((0, 1000), First(MixOnce()));
        _mixer.SetStereoLayout("halves");
        Assert.Equal((1000, 0), First(MixOnce()));
        _mixer.SetLayout([5, 4, 3, 2, 1]);
        Assert.Equal((1d, 0d), _mixer.PanFor(3));
        Assert.Equal((0d, 1d), _mixer.PanFor(4));
        _mixer.SetLayout([2]);
        var (left, right) = _mixer.PanFor(2);
        Assert.Equal(left, right, 10);
    }

    /// <summary>
    /// A channel outside the layout (a hopper's lock-on) plays at full level on both sides,
    /// identical to the mono stream it replaced.
    /// </summary>
    [Fact]
    public void ChannelOutsideTheLayout_PlaysCentredAtFullLevel()
    {
        _mixer.Open(155.0);
        _mixer.Enqueue(155.0, Mono(1000));

        Assert.Equal((1000, 1000), First(MixOnce()));
    }

    [Fact]
    public void LayoutChannels_ArePannedLowLeftHighRight()
    {
        _mixer.SetLayout(new[] { 460.0, 155.0 });
        _mixer.Open(155.0);
        _mixer.Enqueue(155.0, Mono(1000));
        Assert.Equal((1000, 0), First(MixOnce()));
        _mixer.Close(155.0);

        _mixer.Open(460.0);
        _mixer.Enqueue(460.0, Mono(1000));
        var (l, r) = First(MixOnce());
        Assert.Equal(0, l);
        Assert.Equal(1000, r);
    }

    [Fact]
    public void SimultaneousChannels_AreSummed()
    {
        _mixer.Open(155.0);
        _mixer.Open(460.0);
        _mixer.Enqueue(155.0, Mono(1000));
        _mixer.Enqueue(460.0, Mono(500));
        Assert.Equal((1500, 1500), First(MixOnce()));
    }

    [Fact]
    public void Silence_EmitsNothing()
    {
        _mixer.Open(155.0);
        Assert.Null(MixOnce());
    }

    [Fact]
    public void ClosedChannel_IsIgnored()
    {
        _mixer.Enqueue(155.0, Mono(1000));
        Assert.Null(MixOnce());

        _mixer.Open(155.0);
        _mixer.Close(155.0);
        _mixer.Enqueue(155.0, Mono(1000));
        Assert.Null(MixOnce());
    }

    [Fact]
    public void Overflow_IsClamped()
    {
        _mixer.Open(155.0);
        _mixer.Open(460.0);
        _mixer.Enqueue(155.0, Mono(30000));
        _mixer.Enqueue(460.0, Mono(30000));
        Assert.Equal((short.MaxValue, short.MaxValue), First(MixOnce()));
    }

    private List<AudioChunk> MixFor(int ticks)
    {
        var got = new List<AudioChunk>();
        void Handler(AudioChunk c) => got.Add(c);
        _mixer.OnAudio += Handler;
        for (int i = 0; i < ticks; i++) { _mixer.Tick(); _now += AudioMixer.MixIntervalMs; }
        _mixer.OnAudio -= Handler;
        return got;
    }

    private static IEnumerable<short> Left(AudioChunk c)
    {
        for (int i = 0; i < c.Pcm.Length; i += 4) yield return (short)(c.Pcm[i] | (c.Pcm[i + 1] << 8));
    }

    [Fact]
    public void WaitsForThePrebufferBeforePlaying()
    {
        _mixer.Open(155.0);
        _mixer.Enqueue(155.0, Mono(1000, 960)); // 20 ms: less than the cushion
        Assert.Null(MixOnce());

        _mixer.Enqueue(155.0, Mono(1000, 960));
        Assert.NotNull(MixOnce());
    }

    /// <summary>
    /// The crackle bug: a block that is only partly available mid-call must not be emitted with
    /// zeros in it. Every emitted block of a steady tone is the tone all the way through.
    /// </summary>
    [Fact]
    public void MidCallUnderrun_NeverSplicesSilenceIntoABlock()
    {
        _mixer.Open(155.0);
        var rng = new Random(3);
        var emitted = new List<AudioChunk>();
        _mixer.OnAudio += emitted.Add;

        // Bursty producer: 600-700 sample chunks at irregular times, ~real time overall.
        int produced = 0;
        for (int t = 0; t < 2000; t += 5)
        {
            while (produced < t * 48 - rng.Next(0, 1500))
            {
                int n = rng.Next(600, 700);
                _mixer.Enqueue(155.0, Mono(1000, n));
                produced += n;
            }
            if (t % AudioMixer.MixIntervalMs == 0) _mixer.Tick();
            _now += 5;
        }

        Assert.NotEmpty(emitted);
        Assert.All(emitted, c => Assert.All(Left(c), s => Assert.Equal(1000, s)));
    }

    [Fact]
    public void EndOfTransmission_FlushesTheRemainder()
    {
        _mixer.Open(155.0);
        _mixer.Enqueue(155.0, Mono(1000, 1500)); // 31 ms, then the call ends

        Assert.Null(MixOnce());                  // still waiting for the cushion
        _now += AudioMixer.EndGapMs;
        var tail = MixFor(3);

        Assert.Equal(2, tail.Count);             // 960 + 540 padded
        Assert.Equal(540, Left(tail[1]).Count(s => s == 1000));
    }

    [Fact]
    public void SustainedBacklog_IsShedGradually()
    {
        _mixer.Open(155.0);
        int excess = 48 * 100; // 100 ms over the high-water mark
        _mixer.Enqueue(155.0, Mono(1000, 48 * AudioMixer.HighWaterMs + excess));
        int before = _mixer.QueuedSamples(155.0);

        // A producer running at exactly real time: the backlog only shrinks by shedding.
        var blocks = new List<AudioChunk>();
        for (int i = 0; i < 200; i++)
        {
            _mixer.Enqueue(155.0, Mono(1000, 960));
            blocks.AddRange(MixFor(1));
        }

        int after = _mixer.QueuedSamples(155.0);
        // Shed at the 1% ceiling (10 samples a block) the whole time: 2000 samples over 200 blocks.
        Assert.Equal(200 * 10, before - after);
        Assert.Equal(200, blocks.Count);                        // without skipping a block
        Assert.All(blocks, b => Assert.All(Left(b), s => Assert.Equal(1000, s)));
    }
}
