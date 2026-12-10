using Microsoft.Extensions.Logging;
using Moq;
using Xunit;
using OpenScanner.Server.Models;
using OpenScanner.Server.Devices;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Services;

namespace OpenScanner.Tests.Devices;

/// <summary>
/// Tests for the two-mode scan algorithm: FastScan (≤2.4 MHz span) vs FrequencyHop (>2.4 MHz span).
/// </summary>
public class MixedScanTests
{
    private RtlDevice CreateRtlDevice()
    {
        var db = new Mock<IDatabase>();
        var logger = new Mock<ILogger<RtlDevice>>();
        var gps = new Mock<GpsService>(new Mock<ILogger<GpsService>>().Object);
        var toneDetector = new Mock<ToneDetector>(db.Object, new Mock<ILogger<ToneDetector>>().Object);
        var decoderFactory = new Mock<IDecoderFactory>();
        var transcription = new Mock<ITranscriptionService>();
        var recording = new Mock<IRecordingService>();
        var channelService = new Mock<IChannelService>();

        channelService.Setup(x => x.Channels).Returns(new List<Channel>());

        return new RtlDevice(
            db.Object, logger.Object, Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance, toneDetector.Object,
            new Mdc1200Decoder(new Mock<ILogger<Mdc1200Decoder>>().Object),
            decoderFactory.Object, recording.Object, channelService.Object, new OpenScanner.Server.Audio.AudioMixer());
    }

    /// <summary>Starts that outlived a later change left several captures fighting over one dongle.</summary>
    [Fact]
    public async Task StoppingCancelsTheStartsOfRecentChannelChanges()
    {
        using var device = CreateRtlDevice();
        device.Start();
        for (int i = 1; i <= 3; i++)
        {
            var channels = Enumerable.Range(0, i).Select(n => new Channel { Frequency = 155 + n * 0.1, AlphaTag = $"Ch{n}", Mode = "NFM" }).ToList();
            device.Assign(new DeviceAssignment(new SdrDeviceConfig { Id = "sn:1" }, SdrRole.FastScan, channels, new List<ScanBank>()), 0);
        }
        device.Stop();
        await Task.Delay(600);
        Assert.Equal("IDLE", device.GetState().Status);
    }

    [Fact]
    public void CalculateScanBanks_TightCluster2MHz_ReturnsSingleFastScanBank()
    {
        var device = CreateRtlDevice();
        var channels = new List<Channel>
        {
            new() { Frequency = 155.0, AlphaTag = "Ch1", Mode = "NFM" },
            new() { Frequency = 155.5, AlphaTag = "Ch2", Mode = "NFM" },
            new() { Frequency = 156.0, AlphaTag = "Ch3", Mode = "NFM" },
            new() { Frequency = 156.5, AlphaTag = "Ch4", Mode = "NFM" },
            new() { Frequency = 157.0, AlphaTag = "Ch5", Mode = "NFM" }
        };

        var banks = device.CalculateScanBanksForTesting(channels);

        Assert.Single(banks);
        Assert.Equal(ScanMode.FastScan, banks[0].Mode);
        Assert.Equal(2.0, banks[0].SpreadMHz);
        Assert.Equal(5, banks[0].Frequencies.Count);
        Assert.Equal(0, banks[0].DwellTimeMs);
    }

    [Fact]
    public void CalculateScanBanks_Wide5MHz_ReturnsOneFrequencyHopBankPerChannel()
    {
        var device = CreateRtlDevice();
        var channels = new List<Channel>
        {
            new() { Frequency = 150.0, AlphaTag = "Ch1", Mode = "NFM" },
            new() { Frequency = 151.0, AlphaTag = "Ch2", Mode = "NFM" },
            new() { Frequency = 152.0, AlphaTag = "Ch3", Mode = "NFM" },
            new() { Frequency = 153.0, AlphaTag = "Ch4", Mode = "NFM" },
            new() { Frequency = 154.0, AlphaTag = "Ch5", Mode = "NFM" },
            new() { Frequency = 155.0, AlphaTag = "Ch6", Mode = "NFM" }
        };

        var banks = device.CalculateScanBanksForTesting(channels);

        // 5 MHz span → FrequencyHop: one bank per channel
        Assert.Equal(6, banks.Count);
        Assert.All(banks, b => Assert.Equal(ScanMode.FrequencyHop, b.Mode));
        Assert.All(banks, b => Assert.Single(b.Frequencies));
        Assert.All(banks, b => Assert.Equal(1500, b.DwellTimeMs));
    }

    [Fact]
    public void CalculateScanBanks_SingleChannel_ReturnsFastScan()
    {
        var device = CreateRtlDevice();
        var channels = new List<Channel>
        {
            new() { Frequency = 155.0, AlphaTag = "Ch1", Mode = "NFM" }
        };

        var banks = device.CalculateScanBanksForTesting(channels);

        Assert.Single(banks);
        Assert.Equal(ScanMode.FastScan, banks[0].Mode);
        Assert.Equal(0.0, banks[0].SpreadMHz);
    }

    [Fact]
    public void CalculateScanBanks_Exactly2_4MHz_ReturnsFastScan()
    {
        var device = CreateRtlDevice();
        var channels = new List<Channel>
        {
            new() { Frequency = 155.0, AlphaTag = "Ch1", Mode = "NFM" },
            new() { Frequency = 157.4, AlphaTag = "Ch2", Mode = "NFM" }
        };

        var banks = device.CalculateScanBanksForTesting(channels);

        Assert.Single(banks);
        Assert.Equal(ScanMode.FastScan, banks[0].Mode);
        Assert.Equal(2.4, banks[0].SpreadMHz, precision: 6);
    }

    [Fact]
    public void CalculateScanBanks_JustOver2_4MHz_ReturnsFrequencyHop()
    {
        var device = CreateRtlDevice();
        var channels = new List<Channel>
        {
            new() { Frequency = 155.0, AlphaTag = "Ch1", Mode = "NFM" },
            new() { Frequency = 157.5, AlphaTag = "Ch2", Mode = "NFM" }
        };

        var banks = device.CalculateScanBanksForTesting(channels);

        // 2.5 MHz span → FrequencyHop: one bank per channel
        Assert.Equal(2, banks.Count);
        Assert.All(banks, b => Assert.Equal(ScanMode.FrequencyHop, b.Mode));
        Assert.Equal(155.0 + 0.25, banks[0].CenterFrequency);
        Assert.Equal(157.5 + 0.25, banks[1].CenterFrequency);
    }

    [Fact]
    public void CalculateScanBanks_CenterFrequency_IsCorrectlyCalculated()
    {
        var device = CreateRtlDevice();
        var channels = new List<Channel>
        {
            new() { Frequency = 155.0, AlphaTag = "Ch1", Mode = "NFM" },
            new() { Frequency = 157.0, AlphaTag = "Ch2", Mode = "NFM" }
        };

        var banks = device.CalculateScanBanksForTesting(channels);

        Assert.Single(banks);
        Assert.Equal(ScanMode.FastScan, banks[0].Mode);
        Assert.Equal(156.0, banks[0].CenterFrequency, precision: 3);
    }

    [Fact]
    public void CalculateScanBanks_EmptyList_ReturnsEmpty()
    {
        var device = CreateRtlDevice();
        var banks = device.CalculateScanBanksForTesting(new List<Channel>());
        Assert.Empty(banks);
    }

    /// <summary>
    /// Verifies that the pre-roll buffer is cleared immediately after it is flushed
    /// into a new recording. Without this, audio from a previous transmission bleeds
    /// into the start of the next one.
    /// </summary>
    [Fact]
    public async Task PreRollBuffer_IsClearedAfterStartRecording()
    {
        // Arrange
        var db = new Mock<IDatabase>();
        var logger = new Mock<ILogger<RtlDevice>>();
        var gps = new Mock<GpsService>(new Mock<ILogger<GpsService>>().Object);
        var toneDetector = new Mock<ToneDetector>(db.Object, new Mock<ILogger<ToneDetector>>().Object);
        var mockDecoder = new Mock<IDecoder>();
        var decoderFactory = new Mock<IDecoderFactory>();
        var transcription = new Mock<ITranscriptionService>();
        var recording = new Mock<IRecordingService>();
        var channelService = new Mock<IChannelService>();

        var channel = new Channel { Frequency = 155.0, AlphaTag = "Test", Mode = "NFM" };
        channelService.Setup(x => x.Channels).Returns(new List<Channel> { channel });
        decoderFactory.Setup(f => f.GetDecoder(It.IsAny<string>())).Returns(mockDecoder.Object);
        recording.Setup(r => r.IsChannelRecording(It.IsAny<double>())).Returns(false);

        // Keep the mock decoder alive so event hooks remain active
        mockDecoder.Setup(d => d.StartAsync(It.IsAny<Channel>(), It.IsAny<CancellationToken>()))
                   .Returns(async (Channel _, CancellationToken t) => await Task.Delay(Timeout.Infinite, t).ContinueWith(_ => { }));

        var device = new RtlDevice(
            db.Object, logger.Object, Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance, toneDetector.Object,
            new Mdc1200Decoder(new Mock<ILogger<Mdc1200Decoder>>().Object),
            decoderFactory.Object, recording.Object, channelService.Object, new OpenScanner.Server.Audio.AudioMixer());

        // Lock onto the channel — this triggers StartDecoding after a 150ms delay
        device.HoldFrequency(155.0);

        // Wait for the 150ms LockOn delay plus decoder setup
        await WaitForDecoderStart(mockDecoder);

        // Populate the pre-roll buffer by raising OnAudio events on the mock decoder
        var audioChunk = new byte[4096];
        mockDecoder.Raise(d => d.OnAudio += null, audioChunk);
        mockDecoder.Raise(d => d.OnAudio += null, audioChunk);

        Assert.Equal(2, device.GetPreRollBuffer().Length);

        // Act: fire OnActivity to trigger HandleActivity → StartRecording → buffer clear
        int? src = 101, tgt = 202;
        string? tone = null;
        mockDecoder.Raise(d => d.OnActivity += null, src, tgt, tone!);

        // Assert: the pre-roll buffer should be empty immediately after recording starts
        Assert.Empty(device.GetPreRollBuffer());

        // Verify StartRecording was called exactly once
        recording.Verify(r => r.StartParallelRecording(
            It.IsAny<Channel>(),
            It.IsAny<int?>(),
            It.IsAny<int?>(),
            It.IsAny<LinkedList<byte[]>?>()), Times.Once);

        device.Stop();
    }

    /// <summary>
    /// Waits until the device has subscribed to the decoder's events and started it. The
    /// handlers are attached just before StartAsync is called, so this replaces a fixed sleep
    /// that was too short on a busy CI runner (events raised earlier reach no subscriber).
    /// </summary>
    private static async Task WaitForDecoderStart(Mock<IDecoder> decoder)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!decoder.Invocations.Any(i => i.Method.Name == nameof(IDecoder.StartAsync)))
        {
            Assert.True(DateTime.UtcNow < deadline, "Decoder was never started");
            await Task.Delay(10);
        }
    }

    private static (RtlDevice Device, Mock<IDecoder> Decoder, Mock<IRecordingService> Recording, List<Channel> Channels) CreateEncryptedSetup()
    {
        var channels = new List<Channel> { new() { Frequency = 155.0, AlphaTag = "Test", Mode = "P25" } };
        var db = new Mock<IDatabase>();
        var mockDecoder = new Mock<IDecoder>();
        var decoderFactory = new Mock<IDecoderFactory>();
        var recording = new Mock<IRecordingService>();
        var channelService = new Mock<IChannelService>();
        channelService.Setup(x => x.Channels).Returns(channels);
        decoderFactory.Setup(f => f.GetDecoder(It.IsAny<string>())).Returns(mockDecoder.Object);
        recording.Setup(r => r.IsChannelRecording(It.IsAny<double>())).Returns(true);
        mockDecoder.Setup(d => d.StartAsync(It.IsAny<Channel>(), It.IsAny<CancellationToken>()))
                   .Returns(async (Channel _, CancellationToken t) => await Task.Delay(Timeout.Infinite, t).ContinueWith(_ => { }));
        var device = new RtlDevice(
            db.Object, new Mock<ILogger<RtlDevice>>().Object, Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance,
            new Mock<ToneDetector>(db.Object, new Mock<ILogger<ToneDetector>>().Object).Object,
            new Mdc1200Decoder(new Mock<ILogger<Mdc1200Decoder>>().Object),
            decoderFactory.Object, recording.Object, channelService.Object, new OpenScanner.Server.Audio.AudioMixer());
        return (device, mockDecoder, recording, channels);
    }

    /// <summary>
    /// An encrypted call with no key is labelled, and whatever was recorded of it dropped, but a
    /// manual hold stays on the channel and keeps its decoder.
    /// </summary>
    [Fact]
    public async Task EncryptedCall_OnAManualHold_IsLabelledAndStays()
    {
        var (device, mockDecoder, recording, _) = CreateEncryptedSetup();

        device.HoldFrequency(155.0);
        await WaitForDecoderStart(mockDecoder);
        mockDecoder.Raise(d => d.OnEncrypted += null, "AES-256, key ID 12");

        Assert.Equal("AES-256, key ID 12", device.GetState().EncryptedCall);
        recording.Verify(r => r.StopEncryptedRecording(155.0, null), Times.Once);

        await Task.Delay(2300); // past the point where a scan moves on
        Assert.Equal(155.0, device.GetState().CurrentFrequency);
        mockDecoder.Verify(d => d.Stop(), Times.Never);

        // A playable call replaces the label.
        mockDecoder.Raise(d => d.OnActivity += null, (int?)1, (int?)2, (string?)null!);
        Assert.Null(device.GetState().EncryptedCall);
        device.Stop();
    }

    [Fact]
    public async Task EncryptedCall_WhileScanning_MovesOn()
    {
        var (device, mockDecoder, _, channels) = CreateEncryptedSetup();
        device.LockOn(channels[0]);
        await WaitForDecoderStart(mockDecoder);
        channels.Clear(); // so resuming the scan doesn't start a real capture

        mockDecoder.Raise(d => d.OnEncrypted += null, "AES-256, key ID 12");
        Assert.Equal(155.0, device.GetState().CurrentFrequency);

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (device.GetState().CurrentFrequency != null && DateTime.UtcNow < deadline) await Task.Delay(50);
        Assert.Null(device.GetState().CurrentFrequency);
        Assert.Null(device.GetState().EncryptedCall);
        mockDecoder.Verify(d => d.Stop(), Times.Once);
        device.Stop();
    }

    /// <summary>
    /// Verifies that new audio accumulated after a recording starts is not lost —
    /// it should appear in the pre-roll buffer for any subsequent transmission.
    /// </summary>
    [Fact]
    public async Task PreRollBuffer_AccumulatesNewAudioAfterClear()
    {
        var db = new Mock<IDatabase>();
        var logger = new Mock<ILogger<RtlDevice>>();
        var gps = new Mock<GpsService>(new Mock<ILogger<GpsService>>().Object);
        var toneDetector = new Mock<ToneDetector>(db.Object, new Mock<ILogger<ToneDetector>>().Object);
        var mockDecoder = new Mock<IDecoder>();
        var decoderFactory = new Mock<IDecoderFactory>();
        var transcription = new Mock<ITranscriptionService>();
        var recording = new Mock<IRecordingService>();
        var channelService = new Mock<IChannelService>();

        var channel = new Channel { Frequency = 155.0, AlphaTag = "Test", Mode = "NFM" };
        channelService.Setup(x => x.Channels).Returns(new List<Channel> { channel });
        decoderFactory.Setup(f => f.GetDecoder(It.IsAny<string>())).Returns(mockDecoder.Object);
        recording.Setup(r => r.IsChannelRecording(It.IsAny<double>())).Returns(false);

        mockDecoder.Setup(d => d.StartAsync(It.IsAny<Channel>(), It.IsAny<CancellationToken>()))
                   .Returns(async (Channel _, CancellationToken t) => await Task.Delay(Timeout.Infinite, t).ContinueWith(_ => { }));

        var device = new RtlDevice(
            db.Object, logger.Object, Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance, toneDetector.Object,
            new Mdc1200Decoder(new Mock<ILogger<Mdc1200Decoder>>().Object),
            decoderFactory.Object, recording.Object, channelService.Object, new OpenScanner.Server.Audio.AudioMixer());

        device.HoldFrequency(155.0);
        await WaitForDecoderStart(mockDecoder);

        // Simulate audio from TX1 → fire activity → buffer cleared
        var tx1Chunk = new byte[4096];
        mockDecoder.Raise(d => d.OnAudio += null, tx1Chunk);
        int? tx1Src = 1;
        int? tx1Tgt = null;
        string? tx1Tone = null;
        mockDecoder.Raise(d => d.OnActivity += null, tx1Src, tx1Tgt!, tx1Tone!);
        Assert.Empty(device.GetPreRollBuffer());

        // Simulate inter-transmission audio (ambient noise / silence between calls)
        var interChunk = new byte[4096];
        mockDecoder.Raise(d => d.OnAudio += null, interChunk);

        // Buffer should now contain only the post-TX1 audio
        Assert.Single(device.GetPreRollBuffer());

        device.Stop();
    }

    [Fact]
    public void CalculateScanBanks_RealWorldExample_WideSpanUsesFrequencyHop()
    {
        var device = CreateRtlDevice();
        // Total span 158.4 - 155.0325 = 3.37 MHz > 2.4 MHz → FrequencyHop, one bank per channel
        var channels = new List<Channel>
        {
            new() { Frequency = 155.0325, AlphaTag = "Ch1", Mode = "NFM" },
            new() { Frequency = 155.8875, AlphaTag = "Ch2", Mode = "NFM" },
            new() { Frequency = 158.4,    AlphaTag = "Ch3", Mode = "NFM" }
        };

        var banks = device.CalculateScanBanksForTesting(channels);

        Assert.Equal(3, banks.Count);
        Assert.All(banks, b => Assert.Equal(ScanMode.FrequencyHop, b.Mode));
        Assert.All(banks, b => Assert.Single(b.Frequencies));
    }

    [Fact]
    public void StartDebugSpectrum_UpdatesState()
    {
        var device = CreateRtlDevice();
        device.StartDebugSpectrum(162.400);

        var state = device.GetState();
        Assert.Equal("DEBUG", state.Status);
        Assert.Equal(162.400, state.CurrentFrequency);
        Assert.Equal(162.400, state.ManualHoldFrequency);
    }
}
