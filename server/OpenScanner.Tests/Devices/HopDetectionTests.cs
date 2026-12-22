using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using OpenScanner.Server.Audio;
using OpenScanner.Server.Devices;
using OpenScanner.Server.DSP;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;
using OpenScanner.Server.Services;
using Xunit;

namespace OpenScanner.Tests.Devices;

/// <summary>
/// How a hopping scan decides to stop on a channel, from synthetic rtl_sdr samples: noise plus
/// carriers at known offsets from the tuner's center.
/// </summary>
public class HopDetectionTests
{
    private const double Center = 155.0;
    private const int Rate = 1_024_000;

    private static RtlDevice Device(params Channel[] channels)
    {
        var db = new Mock<IDatabase>();
        var channelService = new Mock<IChannelService>();
        channelService.Setup(x => x.Channels).Returns(channels.ToList());
        var device = new RtlDevice(
            db.Object, NullLogger<RtlDevice>.Instance, NullLoggerFactory.Instance,
            new Mock<ToneDetector>(db.Object, NullLogger<ToneDetector>.Instance).Object,
            new Mdc1200Decoder(NullLogger<Mdc1200Decoder>.Instance),
            new Mock<IDecoderFactory>().Object, new Mock<IRecordingService>().Object, channelService.Object, new AudioMixer());
        // Assigned but never started, so no capture runs and only the samples below are seen.
        device.Assign(new DeviceAssignment(new SdrDeviceConfig { Id = "sn:1" }, SdrRole.Hop, channels.ToList(), new List<ScanBank>()), 0);
        return device;
    }

    private static Channel At(double offsetKhz, string tag = "PD", Action<Channel>? with = null)
    {
        var channel = new Channel { Frequency = Center + offsetKhz / 1000, AlphaTag = tag, Mode = "NFM" };
        with?.Invoke(channel);
        return channel;
    }

    /// <summary>Unsigned 8-bit I/Q pairs, as rtl_sdr writes them.</summary>
    private static byte[] Samples(params (double OffsetKhz, double Amplitude)[] carriers)
    {
        var random = new Random(1);
        var samples = new byte[65536];
        for (int n = 0; n < samples.Length / 2; n++)
        {
            double i = 127.5 + (random.NextDouble() - 0.5) * 8, q = 127.5 + (random.NextDouble() - 0.5) * 8;
            foreach (var (offset, amplitude) in carriers)
            {
                double phase = 2 * Math.PI * offset * 1000 * n / Rate;
                i += amplitude * Math.Cos(phase);
                q += amplitude * Math.Sin(phase);
            }
            samples[2 * n] = (byte)Math.Clamp(Math.Round(i), 0, 255);
            samples[2 * n + 1] = (byte)Math.Clamp(Math.Round(q), 0, 255);
        }
        return samples;
    }

    private static string? Heard(RtlDevice device, byte[] samples)
    {
        device.ProcessSamples(samples, samples.Length, Center, Rate);
        return device.GetState().CurrentChannel?.AlphaTag;
    }

    [Fact]
    public void StopsOnAStrongSignalAtOnce()
    {
        using var device = Device(At(-200, "EMS"), At(100, "PD"));
        Assert.Equal("PD", Heard(device, Samples((100, 40))));

        var state = device.GetState();
        Assert.Equal("RECEIVING", state.Status);
        Assert.Equal(155.1, state.CurrentFrequency!.Value, 6);
        Assert.True(state.IsAudioStreaming);
    }

    [Fact]
    public void PicksTheStrongerOfTwoSignals()
    {
        using var device = Device(At(-200, "Weak"), At(100, "Strong"));
        Assert.Equal("Strong", Heard(device, Samples((-200, 15), (100, 45))));
    }

    [Fact]
    public void KeepsScanningThroughNoise_AndPublishesTheSpectrum()
    {
        using var device = Device(At(100));
        for (int i = 0; i < 5; i++) Assert.Null(Heard(device, Samples()));

        var spectrum = device.GetState().RfSpectrum!.ToList();
        Assert.Equal(1024, spectrum.Count);
        Assert.Equal(Center - 0.512, spectrum[0].Frequency, 6);
    }

    /// <summary>One noisy reading must not stop the scan; the same signal twice should.</summary>
    [Fact]
    public void AWeakSignalNeedsTwoReadingsInARow()
    {
        var weak = Samples((100, 10));
        var spectrum = SpectrumEstimator.Estimate(weak, weak.Length, Rate, 1024, 16)!;
        double snr = spectrum.ChannelSnrDb(spectrum.BinForOffset(100_000), spectrum.HalfWidthBins(25_000));

        using var device = Device(At(100));
        device.SetSquelch(snr - 5);
        Assert.Null(Heard(device, weak));
        Assert.Null(Heard(device, Samples())); // gone again: the count starts over
        Assert.Null(Heard(device, weak));
        Assert.Equal("PD", Heard(device, weak));
    }

    [Fact]
    public void PassesOverAvoidedAndSkippedChannels()
    {
        using var avoided = Device(At(100, with: c => c.Avoid = true));
        Assert.Null(Heard(avoided, Samples((100, 40))));

        using var skipped = Device(At(100));
        skipped.AvoidFrequency(155.1, 60);
        Assert.Null(Heard(skipped, Samples((100, 40))));
    }

    [Fact]
    public void ASkipRunsOut()
    {
        using var device = Device(At(100));
        device.AvoidFrequency(155.1, -1);
        Assert.Equal("PD", Heard(device, Samples((100, 40))));
    }

    /// <summary>The tuner leaves a spike at its own center, which is not a transmission.</summary>
    [Fact]
    public void IgnoresItsOwnCenterAndChannelsOutsideTheCapture()
    {
        using var device = Device(At(0, "Center"), At(5000, "Elsewhere"));
        Assert.Null(Heard(device, Samples((0, 40), (100, 40))));
    }

    /// <summary>A narrow channel must not open on its neighbor 12.5 kHz away; a wide one covers it.</summary>
    [Theory]
    [InlineData("narrow", null)]
    [InlineData("wide", "PD")]
    public void BandwidthDecidesWhetherANeighborCounts(string bandwidth, string? heard)
    {
        using var device = Device(At(100, with: c => c.Bandwidth = bandwidth));
        Assert.Equal(heard, Heard(device, Samples((111, 40))));
    }
}
