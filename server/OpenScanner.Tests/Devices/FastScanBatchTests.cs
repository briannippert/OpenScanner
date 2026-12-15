using OpenScanner.Server.Devices;
using OpenScanner.Server.DSP;

namespace OpenScanner.Tests.Devices;

public class FastScanBatchTests
{
    [Theory]
    [InlineData(4, 4, 1)]
    [InlineData(20, 4, 2)]
    [InlineData(20, 1, 1)]
    [InlineData(64, 4, 4)]
    public void EveryChannelCompletesOnceBeforeDispatch(int count, int cores, int workers)
    {
        var batch = new FastScanBatch(count, cores);
        Assert.Equal(workers, batch.Workers);
        int[] visits = new int[count];
        batch.ForEach(i => Interlocked.Increment(ref visits[i]));
        Assert.All(visits, n => Assert.Equal(1, n));
    }

    private sealed class Pipe(byte[] bytes) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) =>
            base.ReadAsync(buffer[..Math.Min(8191, buffer.Length)], token);
    }

    [Theory]
    [InlineData(960000)]
    [InlineData(1440000)]
    [InlineData(2400000)]
    public async Task OddShortReadsAndFinalPartialBatchPreservePcm(int rate)
    {
        var iq = new byte[150002];
        new Random(42).NextBytes(iq);
        var channel = new Channelizer(rate, 48000, 150000, false, 6250, 1800);
        var expected = new byte[channel.MaxOutputBytes(iq.Length)];
        int length = channel.ProcessIQ(iq, iq.Length, expected);
        channel.Reset();

        using var pipe = new Pipe(iq);
        using var actual = new MemoryStream();
        var buffer = new byte[65537];
        var pcm = new byte[channel.MaxOutputBytes(buffer.Length)];
        int carry = 0;
        while (true)
        {
            int read = await FastScanBatch.ReadAsync(pipe, buffer.AsMemory(carry, 65536), rate, default);
            if (read == 0) break;
            if (pipe.Position < pipe.Length) Assert.True(read >= rate / 50);
            int count = read + carry;
            int even = count & ~1;
            actual.Write(pcm, 0, channel.ProcessIQ(buffer, even, pcm));
            carry = count - even;
            if (carry != 0) buffer[0] = buffer[even];
        }
        Assert.Equal(expected[..length], actual.ToArray());
    }
}
