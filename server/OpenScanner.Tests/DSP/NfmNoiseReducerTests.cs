using OpenScanner.Server.DSP;
using OpenScanner.Server.Devices;
using OpenScanner.Server.Models;
using Xunit;

namespace OpenScanner.Tests.DSP;

public class NfmNoiseReducerTests
{
    [Theory]
    [InlineData("NFM", null, true)]
    [InlineData("NFM", "wide", false)]
    [InlineData("FM", "narrow", true)]
    [InlineData("FM", null, false)]
    [InlineData("P25", "narrow", false)]
    [InlineData("AM", null, false)]
    public void OnlyNarrowFmUsesFilter(string mode, string? bandwidth, bool expected)
    {
        var channel = new Channel(154.19, "Dispatch", "", mode) { Bandwidth = bandwidth };
        Assert.Equal(expected, ChannelPipeline.CreateNoiseReducer(channel) != null);
    }

    [Fact]
    public void BypassPreservesInputAndClearsOverlap()
    {
        var filter = new NfmNoiseReducer();
        var pcm = new byte[4096];
        new Random(42).NextBytes(pcm);
        var original = pcm.ToArray();
        filter.Process(pcm, "moderate");
        Assert.Equal(original, pcm);
        Assert.Same(pcm, filter.Process(pcm, "off"));
        Assert.Equal(new byte[4096], filter.Process(new byte[4096], "light"));
    }

    [Fact]
    public void AttenuatesHissWhilePreservingStrongToneAcrossChunks()
    {
        var random = new Random(123);
        var pcm = new byte[96000];
        var samples = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(pcm.AsSpan());
        for (int i = 0; i < samples.Length; i++)
            samples[i] = (short)(random.Next(-1200, 1201) +
                (i < 24000 ? 0 : 8000 * Math.Sin(2 * Math.PI * i / 48)));
        var filter = new NfmNoiseReducer();
        var result = pcm.Chunk(938).SelectMany(b => filter.Process(b, "moderate")).ToArray();
        Assert.Equal(new NfmNoiseReducer().Process(pcm, "moderate"), result);
        static double Power(byte[] bytes, int start) =>
            System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(bytes.AsSpan(start, 24000))
                .ToArray().Average(v => (double)v * v);
        Assert.True(Power(result, 12000) < Power(pcm, 12000) * 0.2);
        Assert.InRange(Power(result, 60000) / Power(pcm, 60000), 0.9, 1.05);
    }
}
