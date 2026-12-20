using System.Diagnostics;

namespace OpenScanner.Server.Audio;

/// <summary>
/// Mixes live channel audio from every SDR into one stereo stream.
///
/// <para>Each open channel has a jitter queue of mono samples. Every
/// <see cref="MixIntervalMs"/> the mixer pulls an equal-length block from each playing queue,
/// pans it, sums the blocks sample-aligned into one interleaved stereo buffer and emits it.
/// Overlapping transmissions play at the same time, even when different dongles hear them.</para>
///
/// <para>Fast-scanned channels are spread left to right by frequency, so each keeps a fixed
/// place in the stereo field. Changing the stereo setting redistributes the current plan. A channel
/// outside the layout (one a hopping SDR has locked on to) plays centred at full level, exactly
/// as the mono stream did before audio was mixed.</para>
///
/// <para><b>Jitter.</b> Channel audio arrives in bursts: one channelizer chunk per USB read,
/// decoder flushes of up to 40 ms. The mix clock is the host's, not the SDR's. Mixing whatever
/// happened to be queued and zero-filling the rest of the block put a few milliseconds of
/// silence into the middle of calls many times a second, which sounded like crackle. Instead:
/// <list type="bullet">
/// <item>a channel waits for <see cref="PrebufferMs"/> of audio before it starts playing;</item>
/// <item>if it runs dry mid-call it goes back to buffering (one clean pause, then a fresh cushion)
/// rather than having its blocks padded with zeros;</item>
/// <item>once its producer has been quiet for <see cref="EndGapMs"/>, the call is over and what's
/// left is played out, padded to a whole block;</item>
/// <item>a queue that stays above <see cref="HighWaterMs"/> (the producer's clock running
/// fast) sheds a few samples per block, spread out, rather than letting latency grow until a
/// hard trim.</item>
/// </list></para>
///
/// <para>The mix runs on its own thread against a <see cref="Stopwatch"/> deadline, so blocks
/// can't overlap or reorder the way timer callbacks could when one ran long.</para>
/// </summary>
public sealed class AudioMixer : IDisposable
{
    /// <summary>Mix period.</summary>
    public const int MixIntervalMs = 20;

    /// <summary>Audio a channel buffers before it starts (or resumes) playing.</summary>
    public const int PrebufferMs = 40;

    /// <summary>A producer quiet for this long has finished its transmission.</summary>
    public const int EndGapMs = 60;

    /// <summary>Above this backlog a channel sheds samples gradually to keep latency bounded.</summary>
    public const int HighWaterMs = 200;

    private const int SampleRate = 48000;
    private const int MixBlockSamples = SampleRate * MixIntervalMs / 1000; // 960 samples
    private const int PrebufferSamples = SampleRate * PrebufferMs / 1000;
    private const int HighWaterSamples = SampleRate * HighWaterMs / 1000;
    private const int MaxQueueSamples = SampleRate / 2; // ~500 ms hard cap
    /// <summary>Most samples shed per block when over the high-water mark (about 1%).</summary>
    private const int MaxShedPerBlock = 10;

    private static readonly (double Left, double Right) Centre = (1.0, 1.0);

    private sealed class ChannelQueue
    {
        public readonly short[] Ring = new short[MaxQueueSamples];
        public int Read;
        public int Count;
        public bool Playing;
        public long LastEnqueueMs;

        public void Push(short s)
        {
            if (Count == Ring.Length) { Read = (Read + 1) % Ring.Length; Count--; }
            Ring[(Read + Count) % Ring.Length] = s;
            Count++;
        }

        public short Pop()
        {
            short s = Ring[Read];
            Read = (Read + 1) % Ring.Length;
            Count--;
            return s;
        }
    }

    private readonly object _lock = new();
    private readonly Dictionary<double, ChannelQueue> _queues = new();
    private readonly Dictionary<double, (double Left, double Right)> _pans = new();
    private double[] _frequencies = [];
    private string _layout = "spread";
    private readonly Func<long> _nowMs;
    private readonly bool _runClock;

    private Thread? _thread;
    private readonly ManualResetEventSlim _wake = new(false);
    private volatile bool _disposed;

    /// <summary>Raised with each mixed block of 48 kHz interleaved stereo.</summary>
    public event Action<AudioChunk>? OnAudio;

    /// <summary>
    /// Raised with each soloed channel's block of 48 kHz mono, before panning, alongside the mix.
    /// </summary>
    public event Action<SoloChannel, AudioChunk>? OnChannelAudio;

    /// <summary>Initializes a new instance of the <see cref="AudioMixer"/> class.</summary>
    public AudioMixer() : this(null, runClock: true) { }

    /// <summary>Test seam: a fake clock, and no mixing thread (the test calls <see cref="Tick"/>).</summary>
    internal AudioMixer(Func<long>? nowMs, bool runClock)
    {
        var sw = Stopwatch.StartNew();
        _nowMs = nowMs ?? (() => sw.ElapsedMilliseconds);
        _runClock = runClock;
    }

    /// <summary>Assign stable positions by frequency across all fast-scanning receivers.</summary>
    public void SetLayout(IEnumerable<double> frequencies)
    {
        var sorted = frequencies.Distinct().Order().ToArray();
        lock (_lock)
        {
            _frequencies = sorted;
            UpdatePans();
        }
    }

    /// <summary>Apply the listening preference without interrupting active audio queues.</summary>
    public void SetStereoLayout(string? layout)
    {
        lock (_lock)
        {
            _layout = layout ?? "spread";
            UpdatePans();
        }
    }

    private void UpdatePans()
    {
        _pans.Clear();
        int count = _frequencies.Length;
        for (int i = 0; i < count; i++)
        {
            double pan = count == 1 ? 0.5 : _layout switch
            {
                "alternate" => i % 2,
                "halves" => i < (count + 1) / 2 ? 0 : 1,
                _ => (double)i / (count - 1)
            };
            _pans[_frequencies[i]] = pan switch
            {
                0 => (1, 0),
                1 => (0, 1),
                _ => (Math.Cos(pan * Math.PI / 2), Math.Sin(pan * Math.PI / 2))
            };
        }
    }

    /// <summary>The pan gains a channel would be mixed at.</summary>
    public (double Left, double Right) PanFor(double frequency)
    {
        lock (_lock) return _pans.TryGetValue(frequency, out var g) ? g : Centre;
    }

    private HashSet<long> _soloedHz = [];
    private readonly Dictionary<double, double> _systems = new();

    /// <summary>
    /// Sets which channels <see cref="OnChannelAudio"/> is raised for: those at least one client
    /// has soloed. The mix is the same either way.
    /// </summary>
    public void SetSoloed(IEnumerable<SoloChannel> channels)
    {
        var hz = channels.Where(c => c.Receiver == Models.Channel.OnSdr).Select(c => c.Hz).ToHashSet();
        lock (_lock) _soloedHz = hz;
    }

    private HashSet<double> _muted = [];
    private HashSet<double> _radioMuted = [];

    internal void ApplyMutes(Services.LiveAudioMuteService.Snapshot state)
    {
        lock (_lock)
        {
            _muted = state.Sdr;
            foreach (var key in _muted)
                if (_queues.ContainsKey(key)) _queues[key] = new ChannelQueue();
            const double radio = Devices.CombinedRadioSource.RadioQueue;
            if (state.Radio.Except(_radioMuted).Any() && _queues.ContainsKey(radio))
                _queues[radio] = new ChannelQueue();
            _radioMuted = state.Radio;
        }
    }

    /// <summary>Opens a channel's queue so its audio is mixed in.</summary>
    /// <param name="frequency">The frequency the audio will be queued under.</param>
    /// <param name="system">For a followed call, the frequency of the trunked system it belongs to:
    /// soloing that channel plays all its calls.</param>
    public void Open(double frequency, double? system = null)
    {
        lock (_lock)
        {
            if (system is double s) _systems[frequency] = s; else _systems.Remove(frequency);
            _queues.TryAdd(frequency, new ChannelQueue());
            if (_runClock && !_disposed && _thread == null)
            {
                _thread = new Thread(RunClock) { IsBackground = true, Name = "AudioMixer", Priority = ThreadPriority.AboveNormal };
                _thread.Start();
            }
        }
        _wake.Set();
    }

    /// <summary>Closes a channel's queue, discarding anything still buffered.</summary>
    public void Close(double frequency)
    {
        lock (_lock)
        {
            _queues.Remove(frequency);
            _systems.Remove(frequency);
        }
    }

    /// <summary>Samples queued for a channel (0 if not open). For tests and diagnostics.</summary>
    internal int QueuedSamples(double frequency)
    {
        lock (_lock) return _queues.TryGetValue(frequency, out var q) ? q.Count : 0;
    }

    /// <summary>Whether a channel's queue is open.</summary>
    public bool IsOpen(double frequency)
    {
        lock (_lock) return _queues.ContainsKey(frequency);
    }

    /// <summary>
    /// Queues 16-bit little-endian mono samples for a channel. Ignored unless the channel is
    /// open. Past the hard cap, the oldest samples are dropped.
    /// </summary>
    public void Enqueue(double frequency, byte[] audio)
    {
        int samples = audio.Length / 2;
        lock (_lock)
        {
            if (_muted.Contains(frequency) || !_queues.TryGetValue(frequency, out var queue)) return;
            for (int i = 0; i < samples; i++)
                queue.Push((short)(audio[i * 2] | (audio[i * 2 + 1] << 8)));
            queue.LastEnqueueMs = _nowMs();
        }
        _wake.Set();
    }

    /// <summary>
    /// Mixes one block. Called by the mixing thread, and directly by tests. Only playing
    /// channels contribute; if none do, nothing is emitted, so the stream only flows while
    /// something is on air.
    /// </summary>
    public void Tick()
    {
        var left = new int[MixBlockSamples];
        var right = new int[MixBlockSamples];
        bool anyAudio = false;
        // Summed, because a trunked system can have several calls at once.
        Dictionary<long, int[]>? soloed = null;
        long now = _nowMs();

        lock (_lock)
        {
            foreach (var (freq, queue) in _queues)
            {
                if (queue.Count == 0) { queue.Playing = false; continue; }

                bool producerDone = now - queue.LastEnqueueMs >= EndGapMs;
                if (!queue.Playing)
                {
                    // Start once there's a cushion, or when the transmission has ended and
                    // what's queued is all there will be.
                    if (queue.Count < PrebufferSamples && !producerDone) continue;
                    queue.Playing = true;
                }
                else if (queue.Count < MixBlockSamples && !producerDone)
                {
                    // Ran dry mid-transmission: pause and rebuild the cushion rather than
                    // splicing silence into this block.
                    queue.Playing = false;
                    continue;
                }

                var gains = _pans.TryGetValue(freq, out var g) ? g : Centre;
                int shed = queue.Count > HighWaterSamples
                    ? Math.Min(MaxShedPerBlock, queue.Count - HighWaterSamples)
                    : 0;
                int shedEvery = shed > 0 ? MixBlockSamples / shed : int.MaxValue;

                int[]? solo = null;
                long hz = SoloChannel.ToHz(_systems.GetValueOrDefault(freq, freq));
                if (_soloedHz.Contains(hz) && !(soloed ??= []).TryGetValue(hz, out solo))
                    soloed[hz] = solo = new int[MixBlockSamples];

                int count = Math.Min(queue.Count, MixBlockSamples);
                for (int i = 0; i < count; i++)
                {
                    // Drop a sample at evenly spaced points: a 1% speed-up nobody can hear,
                    // instead of a jump.
                    if (shed > 0 && i % shedEvery == shedEvery - 1 && queue.Count > count - i) { queue.Pop(); shed--; }
                    short sample = queue.Pop();
                    left[i] += (int)(sample * gains.Left);
                    right[i] += (int)(sample * gains.Right);
                    if (solo != null) solo[i] += sample;
                }
                if (queue.Count == 0) queue.Playing = false;
                anyAudio = true;
            }
        }

        if (!anyAudio) return;

        var stereo = new byte[MixBlockSamples * 4];
        for (int i = 0; i < MixBlockSamples; i++)
        {
            short l = (short)Math.Clamp(left[i], short.MinValue, short.MaxValue);
            short r = (short)Math.Clamp(right[i], short.MinValue, short.MaxValue);
            int o = i * 4;
            stereo[o] = (byte)(l & 0xFF);
            stereo[o + 1] = (byte)((l >> 8) & 0xFF);
            stereo[o + 2] = (byte)(r & 0xFF);
            stereo[o + 3] = (byte)((r >> 8) & 0xFF);
        }

        OnAudio?.Invoke(AudioChunk.Stereo48k(stereo));
        if (soloed == null) return;
        foreach (var (hz, samples) in soloed)
        {
            var mono = new byte[MixBlockSamples * 2];
            for (int i = 0; i < MixBlockSamples; i++)
            {
                short s = (short)Math.Clamp(samples[i], short.MinValue, short.MaxValue);
                mono[i * 2] = (byte)(s & 0xFF);
                mono[i * 2 + 1] = (byte)((s >> 8) & 0xFF);
            }
            OnChannelAudio?.Invoke(SoloChannel.Of(Models.Channel.OnSdr, hz / 1e6), AudioChunk.Mono48k(mono));
        }
    }

    /// <summary>
    /// The mixing clock: one <see cref="Tick"/> per interval against an absolute deadline, so
    /// timing errors don't accumulate. Sleeps while nothing is queued.
    /// </summary>
    private void RunClock()
    {
        var sw = Stopwatch.StartNew();
        long next = sw.ElapsedMilliseconds;
        while (!_disposed)
        {
            if (!HasQueuedAudio())
            {
                _wake.Reset();
                if (!HasQueuedAudio()) _wake.Wait(1000);
                if (_disposed) break;
                next = sw.ElapsedMilliseconds;
            }

            long wait = next - sw.ElapsedMilliseconds;
            if (wait > 0) Thread.Sleep((int)wait);

            try { Tick(); }
            catch (Exception) { /* a faulty listener must not stop the clock */ }

            next += MixIntervalMs;
            // After a stall (GC, suspended VM), resume from now rather than bursting to catch up.
            if (sw.ElapsedMilliseconds - next > 5 * MixIntervalMs) next = sw.ElapsedMilliseconds;
        }
    }

    private bool HasQueuedAudio()
    {
        lock (_lock)
        {
            foreach (var q in _queues.Values) if (q.Count > 0) return true;
            return false;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _disposed = true;
        _wake.Set();
        _thread?.Join(500);
        // _wake is deliberately not disposed: a producer may still Set it after this returns.
    }
}
