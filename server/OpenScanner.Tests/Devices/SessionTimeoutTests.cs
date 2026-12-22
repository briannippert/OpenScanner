using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using OpenScanner.Server.Audio;
using OpenScanner.Server.Devices;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;
using OpenScanner.Server.Services;
using Xunit;

namespace OpenScanner.Tests.Devices;

/// <summary>
/// The session timeout that gives up on a quiet locked channel and resumes the scan.
/// </summary>
public class SessionTimeoutTests
{
    private readonly FakeTimeProvider _time = new();
    private readonly List<Channel> _channels = new() { new() { Frequency = 155.0, AlphaTag = "Test", Mode = "NFM" } };
    private readonly Mock<IDecoder> _decoder = new();
    private bool _recording;

    private RtlDevice Create()
    {
        var db = new Mock<IDatabase>();
        var decoderFactory = new Mock<IDecoderFactory>();
        var recording = new Mock<IRecordingService>();
        var channelService = new Mock<IChannelService>();
        channelService.Setup(x => x.Channels).Returns(_channels);
        decoderFactory.Setup(f => f.GetDecoder(It.IsAny<string>())).Returns(_decoder.Object);
        recording.Setup(r => r.IsChannelRecording(It.IsAny<double>())).Returns(() => _recording);
        _decoder.Setup(d => d.StartAsync(It.IsAny<Channel>(), It.IsAny<CancellationToken>()))
                .Returns(async (Channel _, CancellationToken t) => await Task.Delay(Timeout.Infinite, t).ContinueWith(_ => { }));
        return new RtlDevice(
            db.Object, new Mock<ILogger<RtlDevice>>().Object, NullLoggerFactory.Instance,
            new Mock<ToneDetector>(db.Object, new Mock<ILogger<ToneDetector>>().Object).Object,
            new Mdc1200Decoder(new Mock<ILogger<Mdc1200Decoder>>().Object),
            decoderFactory.Object, recording.Object, channelService.Object, new AudioMixer(),
            time: _time);
    }

    private async Task WaitForDecoderStart()
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!_decoder.Invocations.Any(i => i.Method.Name == nameof(IDecoder.StartAsync)))
        {
            Assert.True(DateTime.UtcNow < deadline, "Decoder was never started");
            await Task.Delay(10);
        }
    }

    // Timer callbacks re-arm from the thread pool, so advance in steps that let them run.
    private async Task Advance(TimeSpan span)
    {
        for (var t = TimeSpan.Zero; t < span; t += TimeSpan.FromMilliseconds(100))
        {
            _time.Advance(TimeSpan.FromMilliseconds(100));
            await Task.Delay(5);
        }
    }

    private int DecoderStops => _decoder.Invocations.Count(i => i.Method.Name == nameof(IDecoder.Stop));

    /// <summary>
    /// A tone-out can hold the recording for 10 s of silence, longer than the 5 s session hang
    /// time. The session timer used to find the recording still open, return, and never
    /// re-arm, so the SDR stayed parked on the channel after the call.
    /// </summary>
    [Fact]
    public async Task ScanResumes_AfterARecordingThatOutlastsTheHangTime()
    {
        var device = Create();
        device.Start();
        device.LockOn(_channels[0]);
        await WaitForDecoderStart();
        _channels.Clear(); // so resuming the scan doesn't start a real capture

        _recording = true;
        _decoder.Raise(d => d.OnAudio += null, new byte[960]);
        await Advance(TimeSpan.FromSeconds(5.5)); // hang time passes, recording still open
        Assert.Equal(0, DecoderStops);

        _recording = false; // the tone hold ends the recording
        await Advance(TimeSpan.FromSeconds(2));

        Assert.Equal(1, DecoderStops);
        Assert.Equal("IDLE", device.GetState().Status);
        device.Stop();
    }

    /// <summary>A timer armed by an automatic lock-on must not end a manual hold made after it.</summary>
    [Fact]
    public async Task ManualHold_SurvivesTheEarlierLockOnsTimer()
    {
        var device = Create();
        device.Start();
        device.LockOn(_channels[0]); // arms the 10 s session timer
        await WaitForDecoderStart();
        device.HoldFrequency(155.0);
        var stopsAfterHold = DecoderStops;

        await Advance(TimeSpan.FromSeconds(25));

        Assert.Equal(stopsAfterHold, DecoderStops);
        Assert.Equal(155.0, device.GetState().ManualHoldFrequency);
        Assert.Equal("MONITORING", device.GetState().Status);
        device.Stop();
    }

    /// <summary>A stopped SDR stays stopped: the pending session timer must not restart the scan.</summary>
    [Fact]
    public async Task Stop_CancelsThePendingSessionTimer()
    {
        var device = Create();
        device.Start();
        device.LockOn(_channels[0]);
        await WaitForDecoderStart();
        device.Stop();
        var stops = DecoderStops;

        await Advance(TimeSpan.FromSeconds(25));

        Assert.Equal(stops, DecoderStops);
        Assert.Equal("IDLE", device.GetState().Status);
    }

    /// <summary>
    /// State is written from the SDR loop, decoder threads and timers at once. Each write is
    /// a read-modify-write, so without a lock one writer's change was lost to another's.
    /// </summary>
    [Fact]
    public async Task ConcurrentStateChanges_AreAllKept()
    {
        var device = Create();
        var update = typeof(RtlDevice).GetMethod("UpdateState",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        Func<ScannerState, ScannerState> bump = s => s with { SignalStrength = s.SignalStrength + 1 };

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
        {
            for (int i = 0; i < 2000; i++) update.Invoke(device, new object[] { bump });
        })));

        Assert.Equal(16000, device.GetState().SignalStrength);
    }
}
