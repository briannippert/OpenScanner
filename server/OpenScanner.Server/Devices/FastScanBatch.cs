namespace OpenScanner.Server.Devices;

/// <summary>One capture loop already runs per SDR. Parallelize only the larger banks,
/// keeping small banks on their reader and avoiding a worker per channel.</summary>
internal sealed class FastScanBatch(int channelCount, int processors)
{
    private readonly ParallelOptions _options = new()
    {
        MaxDegreeOfParallelism = Math.Min(processors, Math.Max(1, (channelCount + 9) / 10))
    };

    internal int ChannelCount => channelCount;

    internal int Workers => _options.MaxDegreeOfParallelism;

    // Two bytes per IQ sample. Coalesce short pipe reads for about 10 ms of RF,
    // while accepting a larger contiguous read when the OS already has one.
    internal static int MinimumBytes(int sampleRate) => Math.Min(65536, sampleRate / 100 * 2);

    internal static ValueTask<int> ReadAsync(Stream stream, Memory<byte> buffer, int sampleRate, CancellationToken token) =>
        stream.ReadAtLeastAsync(buffer, MinimumBytes(sampleRate), throwOnEndOfStream: false, cancellationToken: token);

    internal void ForEach(Action<int> channelize)
    {
        if (Workers == 1)
        {
            for (int i = 0; i < channelCount; i++) channelize(i);
        }
        else
        {
            Parallel.For(0, channelCount, _options, channelize);
        }
    }
}
