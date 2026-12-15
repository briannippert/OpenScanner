using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using OpenScanner.Server.Devices;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;
using Xunit;

namespace OpenScanner.Tests.Devices;

public class P25VoiceActivityTests
{
    private readonly Mock<IDecoder> _decoder = new();

    private ChannelPipeline Start()
    {
        var factory = new Mock<IDecoderFactory>();
        factory.Setup(f => f.GetDecoder("P25")).Returns(_decoder.Object);
        var pipeline = new ChannelPipeline(new Channel(155, "Test", ""), 96000, 48000, 155.025,
            factory.Object, NullLogger.Instance, NullLoggerFactory.Instance);
        pipeline.Start(CancellationToken.None);
        return pipeline;
    }

    [Fact]
    public void FailedSyncAndSilenceStayIdleUntilAudioArrives()
    {
        using var pipeline = Start();
        var events = new List<string>();
        pipeline.OnActivity += (_, src, tgt, _) => events.Add($"start {src}/{tgt}");
        _decoder.Raise(d => d.OnActivity += null, null!, null!, null!);
        _decoder.Raise(d => d.OnMetadata += null, " LCW FEC ERR");
        _decoder.Raise(d => d.OnAudio += null, new byte[128]);
        Assert.False(pipeline.IsActive);
        Assert.Empty(events);

        _decoder.Raise(d => d.OnActivity += null, 123, 1, null!);
        _decoder.Raise(d => d.OnActivity += null, null!, null!, null!);
        Assert.Empty(events);
        pipeline.OnAudio += (_, _) => events.Add("audio");
        _decoder.Raise(d => d.OnAudio += null, new byte[] { 0, 64 });
        Assert.True(pipeline.IsActive);
        Assert.Equal(["start 123/1", "audio"], events);
    }

    [Fact]
    public void EmergencyDoesNotWaitForAudio()
    {
        using var pipeline = Start();
        string? tone = null;
        pipeline.OnActivity += (_, _, _, t) => tone = t;
        _decoder.Raise(d => d.OnActivity += null, 123, 1, "EMRG");
        Assert.Equal("EMRG", tone);
    }
}
