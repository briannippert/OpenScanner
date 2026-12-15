using System.Diagnostics;
using OpenScanner.Server.Devices;
using OpenScanner.Server.DSP;

// Offline DSP measurements: no receiver, external decoder, database or network required.
internal static class FastScanProfile
{
    private static readonly (int Rate, string[] Modes)[] Banks =
    [
        (2_400_000, [.. Enumerable.Repeat("P25", 10), .. Enumerable.Repeat("NFM", 8), "LSM", "LSM"]),
        (1_440_000, ["P25", "P25", "DMR", "NFM"]),
        (960_000, ["LSM", "NFM", "NFM", "NFM"])
    ];

    private sealed class Receiver(int rate, string mode, double offset)
    {
        private readonly Channelizer _dsp = Create(rate, mode, offset);
        private readonly AnalogAudioFilter? _filter = ChannelPipeline.CreateAudioFilter(mode, 48000);
        private readonly byte[] _pcm = new byte[8192];
        private readonly float[]? _power = mode == "NFM" ? new float[4096] : null;

        private static Channelizer Create(int rate, string mode, double offset)
        {
            var profile = ChannelPipeline.FilterProfile(mode == "LSM" ? "P25" : mode);
            return new Channelizer(rate, 48000, offset, false, profile.CutoffHz, profile.DeviationHz,
                mode == "LSM" ? "lsm" : null);
        }

        public int Process(byte[] iq, int count) => _dsp.ProcessIQ(iq, count, _pcm, _power);
        public void Filter(int length) => _filter?.Process(_pcm, length);
    }

    public static void Run(string[] args)
    {
        int seconds = args.Length > 1 ? int.Parse(args[1]) : 5;
        if (seconds is < 1 or > 300) throw new ArgumentOutOfRangeException(nameof(seconds));
        var iq = new byte[65536];
        // Each batch size sees the same repeating input, independent of pipe fragmentation.
        new Random(1234).NextBytes(iq.AsSpan(0, 8192));
        for (int i = 8192; i < iq.Length; i += 8192) Array.Copy(iq, 0, iq, i, 8192);
        Console.WriteLine($"Synthetic FastScan: {Environment.ProcessorCount} logical CPUs, {seconds}s IQ per run");
        foreach (var (rate, modes) in Banks)
        {
            foreach (string mode in modes.Distinct())
            {
                var channel = new Receiver(rate, mode, 150000);
                int bytes = FastScanBatch.MinimumBytes(rate);
                for (int i = 0; i < 100; i++) channel.Filter(channel.Process(iq, bytes));
                long dsp = 0, filter = 0;
                for (int i = 0; i < seconds * 100; i++)
                {
                    long start = Stopwatch.GetTimestamp();
                    int length = channel.Process(iq, bytes);
                    long middle = Stopwatch.GetTimestamp();
                    channel.Filter(length);
                    dsp += middle - start;
                    filter += Stopwatch.GetTimestamp() - middle;
                }
                double scale = 1000.0 / Stopwatch.Frequency / seconds;
                Console.WriteLine($"{rate / 1e6:F2} MSPS {mode,-4} channelize + demod {dsp * scale:F2} ms/s, audio filter {filter * scale:F2} ms/s");
            }
        }
        if (args.Contains("--dsp-only")) return;

        foreach (int pipeRead in new[] { 8192, 65536 })
        foreach (bool legacy in new[] { true, false })
        {
            var jobs = Banks.Select(bank =>
            {
                int rate = bank.Rate;
                var receivers = bank.Modes.Select((mode, i) =>
                    new Receiver(rate, mode, rate * (0.9 * (i + 0.5) / bank.Modes.Length - 0.45))).ToArray();
                var batch = new FastScanBatch(receivers.Length, Environment.ProcessorCount);
                int chunk = legacy ? pipeRead : (int)Math.Ceiling((double)FastScanBatch.MinimumBytes(rate) / pipeRead) * pipeRead;
                int[] lengths = new int[receivers.Length];
                return new Action(() =>
                {
                    for (int left = 2 * rate * seconds; left > 0; left -= chunk)
                    {
                        int count = Math.Min(chunk, left);
                        void Process(int i) => lengths[i] = receivers[i].Process(iq, count);
                        if (legacy) Parallel.For(0, receivers.Length, Process);
                        else batch.ForEach(Process);
                        for (int i = 0; i < receivers.Length; i++) receivers[i].Filter(lengths[i]);
                    }
                });
            }).ToArray();
            using var process = Process.GetCurrentProcess();
            long work = ThreadPool.CompletedWorkItemCount;
            var cpu = process.TotalProcessorTime;
            long allocated = GC.GetTotalAllocatedBytes(true);
            var sw = Stopwatch.StartNew();
            Task.WaitAll(jobs.Select(job => Task.Factory.StartNew(job, TaskCreationOptions.LongRunning)).ToArray());
            sw.Stop();
            allocated = GC.GetTotalAllocatedBytes(true) - allocated;
            cpu = process.TotalProcessorTime - cpu;
            work = ThreadPool.CompletedWorkItemCount - work;
            Console.WriteLine($"{pipeRead / 1024,2} KiB {(legacy ? "original" : "batched ")}: {seconds / sw.Elapsed.TotalSeconds:F2}x realtime, " +
                $"{cpu.TotalMilliseconds / seconds:F0} CPU ms/s, {allocated / 1024.0 / seconds:F0} KiB allocated/s, {work / (double)seconds:F0} pool items/s");
        }
    }
}
