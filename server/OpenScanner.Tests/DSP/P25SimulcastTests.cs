using System.Buffers.Binary;
using OpenScanner.Server.DSP;
using Xunit;
using Xunit.Abstractions;

namespace OpenScanner.Tests.DSP;

public class P25SimulcastTests(ITestOutputHelper output)
{
    [Fact]
    public void TwoSites_RecoversKnownDibitsAcrossChunkBoundaries()
    {
        byte[] iq = SimulcastFixture.Generate();
        byte[] expected = File.ReadAllBytes(OffAirFixtures.PathOf(OffAirFixtures.P25 + ".dibits"));
        foreach (string? mode in new string?[] { null, "lsm", "auto" })
        {
            var channelizer = new Channelizer(96000, 48000, -25000, false, 6250, 5000, mode);
            var pcm = new List<byte>();
            var buffer = new byte[channelizer.MaxOutputBytes(4094)];
            foreach (var chunk in iq.Chunk(4094))
            {
                int count = channelizer.ProcessIQ(chunk, chunk.Length, buffer);
                pcm.AddRange(buffer[..count]);
            }

            // Compare hard decisions at the best fixed timing, allowing for the FIR,
            // pulse-shaping and optional block delays. Exclude filter transients.
            var data = pcm.ToArray();
            int best = int.MaxValue;
            int delay = mode == null ? 0 : 480;
            for (int start = delay; start < delay + 200; start++)
            {
                int errors = 0;
                for (int k = 100; k < expected.Length - 100; k++)
                {
                    int sample = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan((start + k * 10) * 2));
                    int dibit = (sample < 0 ? 2 : 0) | (Math.Abs(sample) > 6144 ? 1 : 0);
                    if (dibit != expected[k]) errors++;
                }
                best = Math.Min(best, errors);
            }
            output.WriteLine($"{mode ?? "C4FM"}: {best} errors in {expected.Length - 200} dibits");
            if (mode != null) Assert.True(best < expected.Length / 100, $"{mode}: {best} dibit errors");
        }
    }
}
