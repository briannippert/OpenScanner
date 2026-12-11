using System.IO.Compression;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;
using OpenScanner.Server.Services;
using OpenScanner.Server.Services.LocalStations;

namespace OpenScanner.Tests.Services.LocalStations;

public class AutoConfigureTests
{
    [Fact]
    public void TriesP25ForAnalogOnlyPublicSafetyLicenses()
    {
        var station = new FccArchive.Station("TEST", "Dispatch", "", "", 155, 0, 0,
            ["11K2F3E", "11K2F1D"], "NFM", "PW");

        Assert.Equal(new[] { "P25", "NFM" }, AutoConfigureService.TrialModes([station]));
        Assert.Equal(new[] { "NFM" }, AutoConfigureService.TrialModes([station with { ServiceCode = "IG" }]));
    }

    [Fact]
    public void SurveyDetectsEnergyOnTheCandidateAboveTheLocalFloor()
    {
        var background = Enumerable.Range(0, 30).Select(i => new SpectrumPoint(155.02 + i * .002, -50)).ToArray();
        Assert.False(AutoConfigureService.HasSurveySignal([.. background, new(155, -47), new(155.015, -20)], 155));
        Assert.True(AutoConfigureService.HasSurveySignal([.. background, new(155.003, -39)], 155));
    }

    [Theory]
    [InlineData(155.25, true)]
    [InlineData(483.5, true)]
    [InlineData(773.5, true)]
    [InlineData(853.5, true)]
    [InlineData(118.5, false)]
    [InlineData(440, false)]
    [InlineData(778, false)]
    [InlineData(915, false)]
    public void FiltersToBandsUsedByPublicSafety(double frequency, bool included)
    {
        Assert.Equal(included, AutoConfigureService.IsPublicSafetyBand(frequency));
    }

    [Fact]
    public void PacksFrequenciesIntoWidebandWindowsAndKeepsModeAlternativesTogether()
    {
        var windows = AutoConfigureService.BuildWindows([
            new Channel(460, "UHF", "", "NFM"),
            new Channel(155, "VHF", "", "P25"),
            new Channel(156.5, "VHF 2", "", "NFM"),
            new Channel(155, "VHF", "", "NFM"),
            new Channel(461, "UHF 2", "", "NFM")
        ]);

        Assert.Equal(2, windows.Count);
        Assert.Equal(new[] { 155, 156.5 }, windows[0].Select(group => group[0].Frequency));
        Assert.Equal(2, windows[0][0].Length);
        Assert.Equal(new[] { 460.0, 461.0 }, windows[1].Select(group => group[0].Frequency));
    }

    [Fact]
    public async Task CyclesModesAndSavesOnlyTheModeWithVerifiedAudio()
    {
        var dir = Path.Combine(Path.GetTempPath(), "fcc-auto-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using (var zip = ZipFile.Open(Path.Combine(dir, "fcc-land-mobile.zip"), ZipArchiveMode.Create))
            {
                void Add(string n, string content) { using var w = new StreamWriter(zip.CreateEntry(n).Open()); w.Write(content); }
                var site = new string[27]; Array.Fill(site, "");
                site[0] = "LO"; site[1] = "1"; site[4] = "TEST"; site[6] = "F"; site[8] = "1"; site[12] = "Town"; site[14] = "PA";
                site[19] = "40"; site[20] = "0"; site[21] = "0"; site[22] = "N"; site[23] = "75"; site[24] = "0"; site[25] = "0"; site[26] = "W";
                Add("LO.dat", string.Join('|', site)); Add("HD.dat", "HD|1|||TEST|A\n"); Add("EN.dat", "EN|1|||TEST|L||Fire\n");
                Add("FR.dat", "FR|1|||TEST||1|1|FB||155.25\n");
                Add("EM.dat", "EM|1|||TEST|1|1|155.25||11K2F3E\nEM|1|||TEST|1|1|155.25||8K10F1E\n");
            }
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Database:DataDir"] = dir }).Build();
            var stationService = new LocalStationService(Mock.Of<IHttpClientFactory>(), config);
            var gps = new GpsService(NullLogger<GpsService>.Instance);
            using var fix = JsonDocument.Parse("{\"mode\":3,\"lat\":40,\"lon\":-75}"); gps.ParseTpv(fix.RootElement);
            var db = new Mock<IDatabase>(); db.Setup(d => d.GetAllChannelsAsync()).ReturnsAsync(Array.Empty<Channel>());
            var saved = new List<Channel>(); db.Setup(d => d.AddChannelAsync(It.IsAny<Channel>())).Callback<Channel>(c => saved.Add(c)).ReturnsAsync(1);
            var recording = new Mock<IRecordingService>();
            Channel? lastP25 = null;
            recording.Setup(r => r.WhenFinalized()).Returns(async () => {
                await Task.Delay(20);
                if (lastP25 != null) recording.Raise(r => r.OnVerifiedAudio += null, lastP25, 2.0);
            });
            recording.Setup(r => r.IsChannelRecording(155.25)).Returns(true);
            var seen = new System.Collections.Concurrent.ConcurrentBag<string>();
            var channelService = new Mock<IChannelService>();
            channelService.Setup(c => c.SetTemporaryChannels(It.IsAny<IReadOnlyList<Channel>>())).Callback<IReadOnlyList<Channel>>(batch => {
                foreach (var c in batch) { seen.Add(c.Mode); if (c.Mode == "P25") lastP25 = c; }
            });
            var radio = new Mock<IRadioSource>(); radio.Setup(r => r.GetState()).Returns(new ScannerState("SCANNING", 0));
            var service = new AutoConfigureService(stationService, gps, channelService.Object, db.Object, recording.Object, radio.Object, NullLogger<AutoConfigureService>.Instance)
            { RunDuration = TimeSpan.FromMilliseconds(600), BatchDuration = TimeSpan.FromMilliseconds(100) };
            Assert.True(service.Start(null, true));
            var until = DateTime.UtcNow.AddSeconds(10); while (service.Running && DateTime.UtcNow < until) await Task.Delay(20);
            Assert.False(service.Running); Assert.Null(service.Error);
            Assert.Contains("NFM", seen); Assert.Contains("P25", seen);
            Assert.Equal("P25", Assert.Single(saved).Mode);
            Assert.Equal(1, service.Added);
            channelService.Verify(c => c.ReloadChannels(), Times.Once);
            recording.Verify(r => r.StopParallelRecording(155.25, null), Times.AtLeastOnce);
            radio.Verify(r => r.AvoidFrequency(155.25, 2), Times.AtLeastOnce);
            service.RunDuration = TimeSpan.FromSeconds(10);
            Assert.True(service.Start(null, true));
            await Task.Delay(200);
            service.Cancel();
            until = DateTime.UtcNow.AddSeconds(5); while (service.Running && DateTime.UtcNow < until) await Task.Delay(20);
            Assert.False(service.Running);
            Assert.Equal("Cancelled", service.Status);
            Assert.Single(saved);
            var radioOnly = new Mock<IRadioSource>();
            radioOnly.As<IZoneReceiver>().Setup(r => r.HasSdr).Returns(false);
            var unsupported = new AutoConfigureService(stationService, gps, channelService.Object, db.Object, recording.Object, radioOnly.Object, NullLogger<AutoConfigureService>.Instance);
            Assert.False(unsupported.Start(null, true));
        }
        finally { Directory.Delete(dir, true); }
    }
}
