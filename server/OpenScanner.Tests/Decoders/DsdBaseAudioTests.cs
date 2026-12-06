using Microsoft.Extensions.Logging.Abstractions;
using OpenScanner.Server.Decoders;
using Xunit;

namespace OpenScanner.Tests.Decoders;

public class DsdBaseAudioTests
{
    /// <summary>A stream that returns reads of a fixed size, so chunk boundaries fall where the test says.</summary>
    private sealed class ChunkedStream(byte[] data, int chunk) : MemoryStream(data)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) =>
            base.ReadAsync(buffer[..Math.Min(buffer.Length, chunk)], token);
    }

    private static byte[] Pcm(int samples)
    {
        var b = new byte[samples * 2];
        for (int i = 0; i < samples; i++)
        {
            short s = (short)(8000 * Math.Sin(2 * Math.PI * 1000 * i / 48000.0));
            b[2 * i] = (byte)s; b[2 * i + 1] = (byte)(s >> 8);
        }
        return b;
    }

    private static async Task<byte[]> Read(byte[] pcm, int readSize)
    {
        var decoder = new WFM(NullLogger<WFM>.Instance); // a DSDBase with 3x gain
        var output = new List<byte>();
        decoder.OnAudio += output.AddRange;
        await decoder.ReadAudioForTest(new ChunkedStream(pcm, readSize));
        return output.ToArray();
    }

    /// <summary>
    /// The old reader passed an odd trailing byte through and then treated the next read's first
    /// byte as a sample start: with gain, everything after it was static.
    /// </summary>
    [Fact]
    public async Task OddReads_GiveTheSameSamplesAsWholeOnes()
    {
        var pcm = Pcm(48000);
        var whole = await Read(pcm, pcm.Length);
        var odd = await Read(pcm, 1023);

        Assert.Equal(whole.Length, odd.Length);
        Assert.Equal(whole, odd);

        // And the gain really was applied.
        short first = (short)(whole[20] | (whole[21] << 8));
        short raw = (short)(pcm[20] | (pcm[21] << 8));
        Assert.Equal(Math.Clamp(raw * 3, short.MinValue, short.MaxValue), first);
    }

    /// <summary>Every whole sample read is passed on at once: nothing is held for the next call.</summary>
    [Fact]
    public async Task NothingIsHeldBack()
    {
        var pcm = Pcm(100);
        var output = await Read(pcm, 7);
        Assert.Equal(pcm.Length, output.Length);
    }
}
