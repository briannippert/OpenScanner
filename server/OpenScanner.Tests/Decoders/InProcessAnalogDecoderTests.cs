using Microsoft.Extensions.Logging.Abstractions;
using OpenScanner.Server.Decoders;
using OpenScanner.Server.Devices;
using OpenScanner.Server.Models;
using Xunit;

namespace OpenScanner.Tests.Decoders;

public class InProcessAnalogDecoderTests
{
    /// <summary>A stream that hands back reads of fixed, possibly odd, sizes.</summary>
    private sealed class ChunkedStream(byte[] data, int chunk) : MemoryStream(data)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) =>
            base.ReadAsync(buffer[..Math.Min(buffer.Length, chunk)], token);
    }

    private static async Task<byte[]> Decode(byte[] iq, int readSize)
    {
        var channel = new Channel { Frequency = 155.0, Mode = "NFM", AlphaTag = "T" };
        using var pipeline = new ChannelPipeline(
            channel, InProcessAnalogDecoder.CaptureRate, 48000,
            155.0 - InProcessAnalogDecoder.TuneOffsetHz / 1e6,
            null, NullLogger.Instance, NullLoggerFactory.Instance)
        {
            // Monitor passes every sample, so the output is the whole demodulated stream.
            MonitorUntil = DateTime.MaxValue,
        };
        var output = new List<byte>();
        pipeline.OnAudio += (_, a) => output.AddRange(a);
        pipeline.OnMonitorAudio += (_, a) => output.AddRange(a);

        await InProcessAnalogDecoder.ReadIqAsync(new ChunkedStream(iq, readSize), pipeline, CancellationToken.None);
        return output.ToArray();
    }

    [Fact]
    public async Task OddSizedReads_DecodeTheSameAsEvenOnes()
    {
        // An FM carrier at the channel with a 1 kHz tone. A dropped odd byte would swap I and Q
        // for the rest of the stream, mirroring the spectrum and moving the carrier off-channel.
        var rng = new Random(7);
        int n = InProcessAnalogDecoder.CaptureRate / 4;
        var iq = new byte[n * 2];
        double phase = 0;
        for (int k = 0; k < n; k++)
        {
            double inst = InProcessAnalogDecoder.TuneOffsetHz + 2500 * Math.Sin(2 * Math.PI * 1000 * k / InProcessAnalogDecoder.CaptureRate);
            phase += 2 * Math.PI * inst / InProcessAnalogDecoder.CaptureRate;
            iq[2 * k] = (byte)Math.Clamp(127.5 + 60 * Math.Cos(phase) + rng.NextDouble() - 0.5, 0, 255);
            iq[2 * k + 1] = (byte)Math.Clamp(127.5 + 60 * Math.Sin(phase) + rng.NextDouble() - 0.5, 0, 255);
        }

        var even = await Decode(iq, 32768);
        var odd = await Decode(iq, 32767);

        Assert.True(even.Length > 0);
        Assert.Equal(even.Length, odd.Length);
        Assert.Equal(even, odd);
    }
}
