using System.Reflection;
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
/// A page's dispatch often keys up a few seconds after the tones. Both belong in one recording,
/// in Fast Scan (parallel) and on a locked channel.
/// </summary>
public class ToneHoldTests
{
    private const double Frequency = 155.0;
    private readonly FakeTimeProvider _time = new();
    private readonly Channel _channel = new() { Frequency = Frequency, AlphaTag = "Fire", Mode = "NFM" };
    private readonly FakeRecordingService _recording = new();
    private readonly Mock<IDecoder> _decoder = new();
    private readonly List<RadioEvent> _events = [];

    private async Task<RtlDevice> CreateAsync()
    {
        var db = new Mock<IDatabase>();
        db.Setup(d => d.GetAllFireTonesAsync()).ReturnsAsync(new FireToneSet[]
        {
            new() { Name = "Station 1", FrequencyA = 1010.5 },
            new() { Name = "Station 2", FrequencyA = 600 },
        });
        var detector = new ToneDetector(db.Object, NullLogger<ToneDetector>.Instance, _time);
        for (int i = 0; i < 500 && detector.ToneCount == 0; i++) await Task.Delay(10);

        var factory = new Mock<IDecoderFactory>();
        factory.Setup(f => f.GetDecoder(It.IsAny<string>())).Returns(_decoder.Object);
        _decoder.Setup(d => d.StartAsync(It.IsAny<Channel>(), It.IsAny<CancellationToken>()))
            .Returns(async (Channel _, CancellationToken t) => await Task.Delay(Timeout.Infinite, t).ContinueWith(_ => { }));
        var channels = new Mock<IChannelService>();
        channels.Setup(c => c.Channels).Returns(new List<Channel>());

        var device = new RtlDevice(db.Object, NullLogger<RtlDevice>.Instance, NullLoggerFactory.Instance, detector,
            new Mdc1200Decoder(new Mock<ILogger<Mdc1200Decoder>>().Object), factory.Object, _recording,
            channels.Object, new AudioMixer(), time: _time);
        device.OnNewEvent += _events.Add;
        return device;
    }

    private async Task<RtlDevice> CreateParallelAsync()
    {
        var device = await CreateAsync();
        var pipeline = new ChannelPipeline(_channel, 2_400_000, 48000, Frequency, new Mock<IDecoderFactory>().Object,
            NullLogger.Instance, NullLoggerFactory.Instance, 10);
        typeof(RtlDevice).GetField("_parallelPipelines", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(device, new List<ChannelPipeline> { pipeline });
        return device;
    }

    private static void Call(RtlDevice device, string method, params object?[] args) =>
        typeof(RtlDevice).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(device, args);

    private void KeyUp(RtlDevice device) => Call(device, "HandleParallelActivity", _channel, null, null, null);
    private void Drop(RtlDevice device) => Call(device, "HandleParallelActivityEnded", _channel);

    // The device limits how often audio re-arms its timer by the real clock, so let that pass first.
    private async Task PlayAsync(RtlDevice device, double hz, double seconds)
    {
        for (double t = 0; t < seconds; t += 0.5)
        {
            Call(device, "HandleParallelAudio", _channel, Sine(hz, Math.Min(0.5, seconds - t)), null);
            _time.Advance(TimeSpan.FromMilliseconds(500));
        }
        await Task.Delay(510);
        Call(device, "HandleParallelAudio", _channel, Sine(hz, 0.02), null);
    }

    private static byte[] Sine(double hz, double seconds)
    {
        var pcm = new byte[(int)(48000 * seconds) * 2];
        for (int i = 0; i < pcm.Length / 2; i++)
            BitConverter.TryWriteBytes(pcm.AsSpan(i * 2), (short)(12000 * Math.Sin(2 * Math.PI * hz * i / 48000)));
        return pcm;
    }

    // Timer callbacks run on the thread pool, so advance in steps that let them.
    private async Task Quiet(double seconds)
    {
        for (double t = 0; t < seconds; t += 0.25)
        {
            _time.Advance(TimeSpan.FromMilliseconds(250));
            await Task.Delay(4);
        }
    }

    [Fact]
    public async Task FastScan_KeepsTonesAndALateDispatchInOneRecording()
    {
        var device = await CreateParallelAsync();
        KeyUp(device);
        await PlayAsync(device, 1010.5, 2);
        await Quiet(2.5);
        Drop(device);
        await Quiet(5);
        Assert.Empty(_recording.Stopped);

        KeyUp(device);
        await PlayAsync(device, 300, 4); // stands in for the voice
        await Quiet(1);
        Drop(device);

        Assert.Single(_recording.Started);
        Assert.Equal((Frequency, "Station 1"), Assert.Single(_recording.Stopped));
        Assert.Equal($"log_{Frequency}", Assert.Single(_events).TransmissionId);
    }

    [Fact]
    public async Task FastScan_EndsTheRecordingWhenNoDispatchFollows()
    {
        var device = await CreateParallelAsync();
        KeyUp(device);
        await PlayAsync(device, 1010.5, 2);
        Drop(device);
        await Quiet(9);
        Assert.Empty(_recording.Stopped);
        await Quiet(2);
        Assert.Equal((Frequency, "Station 1"), Assert.Single(_recording.Stopped));

        // The next call on the channel ends as usual.
        KeyUp(device);
        await PlayAsync(device, 300, 1);
        Drop(device);
        Assert.Equal((Frequency, null), _recording.Stopped[^1]);
        Assert.Equal(2, _recording.Stopped.Count);
    }

    [Fact]
    public async Task FastScan_ASecondPageRestartsTheWait()
    {
        var device = await CreateParallelAsync();
        KeyUp(device);
        await PlayAsync(device, 1010.5, 2);
        Drop(device);
        await Quiet(8);
        KeyUp(device);
        await PlayAsync(device, 600, 2);
        Drop(device);
        await Quiet(8);

        Assert.Empty(_recording.Stopped);
        Assert.Equal(["Station 1", "Station 2"], _events.Select(e => e.Label));
        Assert.Single(_events.Select(e => e.TransmissionId).Distinct());
    }

    [Theory]
    [InlineData(false, 9, 11)] // tones only: held for the dispatch
    [InlineData(true, 1, 3)]   // dispatch heard: ends after the usual 2 s
    public async Task LockedChannel_WaitsOnlyUntilTheDispatchIsHeard(bool withVoice, double stillOpen, double ended)
    {
        var device = await CreateAsync();
        device.Start();
        device.HoldFrequency(Frequency);
        device.LockOn(_channel);
        for (int i = 0; i < 500 && !_decoder.Invocations.Any(c => c.Method.Name == nameof(IDecoder.StartAsync)); i++) await Task.Delay(10);

        _decoder.Raise(d => d.OnActivity += null, null!, null!, null!);
        _decoder.Raise(d => d.OnAudio += null, Sine(1010.5, 2));
        if (withVoice) _decoder.Raise(d => d.OnAudio += null, Sine(300, 4));
        await Task.Delay(510);
        _decoder.Raise(d => d.OnAudio += null, Sine(withVoice ? 300 : 1010.5, 0.02));

        await Quiet(stillOpen);
        Assert.Empty(_recording.Stopped);
        await Quiet(ended - stillOpen);
        Assert.Equal((Frequency, "Station 1"), Assert.Single(_recording.Stopped));
        device.Stop();
    }
}
