using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using OpenScanner.Server;
using OpenScanner.Server.Audio;
using OpenScanner.Server.Controllers;
using OpenScanner.Server.Devices;
using OpenScanner.Server.Devices.Dm1701;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;
using OpenScanner.Server.Services;

namespace OpenScanner.Tests;

/// <summary>A DM-1701 and an SDR as one scanner: the real DM-1701 source on a fake radio, a mocked SDR, and a real database.</summary>
public sealed class CombinedRadioSourceTests : IAsyncLifetime
{
    private const double Police = 155.0325, Fire = 154.28;

    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"openscanner_combined_{Guid.NewGuid():N}.db");
    private readonly ReceiverSetup _setup = ReceiverSetup.From(ReceiverSetup.BothProvider);
    private readonly FakeDm1701 _radio = new();
    private readonly Mock<IRadioSource> _sdr = new();
    private readonly Mock<IRecordingService> _recording = new();
    private readonly AudioMixer _mixer = new(() => 0, runClock: false);
    private readonly Database _db;
    private readonly ChannelService _channels;
    private readonly Dm1701RadioSource _dm1701;
    private readonly CombinedRadioSource _both;
    private ScannerState _sdrState = new("SCANNING", 0, IsHardwareConnected: true, DeviceName: "RTL2838", DevicePort: "SDR 1", Squelch: 8);

    public CombinedRadioSourceTests()
    {
        _db = new Database(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = $"Data Source={_dbPath}",
        }).Build(), NullLogger<Database>.Instance);
        _channels = new ChannelService(_db, NullLogger<ChannelService>.Instance);
        _dm1701 = new Dm1701RadioSource(
            _radio, new Dm1701ChannelSync(_db), new ToneDetector(_db, NullLogger<ToneDetector>.Instance),
            new Mdc1200Decoder(NullLogger<Mdc1200Decoder>.Instance), _db, _recording.Object, _channels,
            TimeProvider.System, NullLogger<Dm1701RadioSource>.Instance, _setup);
        _sdr.Setup(s => s.GetState()).Returns(() => _sdrState);
        _sdr.Setup(s => s.GetDiagnostics()).Returns(new RadioDiagnostics(0, 0));
        _both = new CombinedRadioSource(_sdr.Object, _dm1701, _dm1701, _mixer, _channels);
    }

    /// <summary>More channels in the first zone, so the radio still scans when it gives some up.</summary>
    public async Task InitializeAsync()
    {
        _radio.Zones[0] = ("HOME", _radio.Zones[0].Channels
            .Append(new FakeDm1701.RadioChannel("X0", 150_000_000, "fm")).Append(new FakeDm1701.RadioChannel("X1", 150_100_000, "fm")).ToArray());
        await _dm1701.StartAsync(CancellationToken.None);
        await Until(() => _radio.Scan == "zone" && _channels.Channels.Count == 4 && _both.GetState().IsHardwareConnected, "it scans");
    }

    public async Task DisposeAsync()
    {
        await _dm1701.StopAsync(CancellationToken.None);
        _mixer.Dispose();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
            try { File.Delete(_dbPath + suffix); } catch (IOException) { /* best effort */ }
    }

    private static async Task Until(Func<bool> condition, string what, int seconds = 8)
    {
        for (int i = 0; i < seconds * 50; i++)
        {
            if (condition()) return;
            await Task.Delay(20);
        }
        Assert.Fail($"Timed out waiting until {what}");
    }

    private ScannerController Api => new(_db, _both);

    private async Task<Channel> Listed(string name) => (await _db.GetAllChannelsAsync()).Single(c => c.AlphaTag == name);

    private async Task<IActionResult> Move(string name, string receiver)
    {
        var channel = await Listed(name);
        channel.Receiver = receiver;
        var result = await Api.UpdateChannel(channel.Id!.Value, channel);
        await Until(() => _channels.Channels.Any(c => c.AlphaTag == name && c.Receiver == receiver), "the list is read again");
        return result;
    }

    [Fact]
    public async Task ChannelGivenToTheSdr_IsSkippedByTheRadio_AndPlannedForTheSdr()
    {
        _radio.Moving = true;
        var enumerator = new Mock<IDeviceEnumerator>();
        enumerator.Setup(e => e.EnumerateAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Array.Empty<SdrDeviceInfo>());
        var manager = new SdrManager(new SdrDeviceService(_db, enumerator.Object, NullLogger<SdrDeviceService>.Instance),
            _channels, _db, NullLogger<SdrManager>.Instance, _setup);
        manager.Replan();
        Assert.Equal(0, manager.Current.Plan.ScannedCount);

        Assert.IsType<OkResult>(await Move("FIRE", Channel.OnSdr));
        await Until(() => _radio.Skipped.Keys.SequenceEqual(new[] { 1 }), "the radio leaves it out", 20);
        manager.Replan();
        Assert.Equal(Fire, Assert.Single(manager.Current.Plan.Devices.SelectMany(d => d.Channels)).Frequency);
        Assert.DoesNotContain(_radio.Commands, c => c == "write");

        Assert.IsType<OkResult>(await Move("FIRE", Channel.OnDm1701));
        await Until(() => _radio.Skipped.IsEmpty, "the radio scans it again", 20);
        Assert.DoesNotContain(_radio.Commands, c => c == "write");
    }

    [Fact]
    public async Task SdrChannels_StayWhenTheZoneChanges()
    {
        await Api.AddChannel(new Channel(460.1, "UHF", "", "NFM"));      // no receiver given: the SDR's
        await Move("FIRE", Channel.OnSdr);
        Assert.True(await _both.SetZoneAsync(1));                        // also has FIRE
        var listed = (await _db.GetAllChannelsAsync()).ToList();
        Assert.Equal(new[] { Fire, 158.4, 460.1 }, listed.Select(c => c.Frequency));
        Assert.Equal(new[] { false, true, false }, listed.Select(c => c.IsOnRadio));
    }

    [Fact]
    public async Task ChannelTheZoneLacks_IsAddedToTheRadio_WhenGivenToIt()
    {
        await Api.AddChannel(new Channel(151.04, "DPW", "Public works", "NFM") { Receiver = Channel.OnSdr });
        Assert.DoesNotContain(_radio.Commands, c => c == "write");
        Assert.IsType<OkResult>(await Move("DPW", Channel.OnDm1701));
        Assert.Contains("DPW", _radio.Zones[0].Channels.Select(c => c.Name));
        Assert.Equal("Public works", (await Listed("DPW")).Description);

        await Api.AddChannel(new Channel(100.1, "BROADCAST", "", "WFM") { Receiver = Channel.OnSdr });
        var broadcast = await Listed("BROADCAST");
        broadcast.Receiver = Channel.OnDm1701;
        Assert.IsType<ContentResult>(await Api.UpdateChannel(broadcast.Id!.Value, broadcast));
        Assert.False((await Listed("BROADCAST")).IsOnRadio);
    }

    [Fact]
    public async Task DeletedSdrChannel_GoesBackToTheRadiosZone()
    {
        await Move("FIRE", Channel.OnSdr);
        Assert.IsType<OkResult>(await Api.DeleteChannel((await Listed("FIRE")).Id!.Value));
        Assert.True((await Listed("FIRE")).IsOnRadio);
    }

    [Fact]
    public async Task UpdateWithoutAReceiver_KeepsIt_AndAFrequencyIsListedOnce()
    {
        var fire = await Listed("FIRE");
        (fire.Receiver, fire.Description) = (null, "Fireground");
        await Api.UpdateChannel(fire.Id!.Value, fire);
        Assert.True((await Listed("FIRE")).IsOnRadio);

        var refused = Assert.IsType<ContentResult>(await Api.AddChannel(new Channel(Fire, "AGAIN", "", "NFM") { Receiver = Channel.OnSdr }));
        Assert.Contains("edit that channel", refused.Content);
        fire.Receiver = "HAM";
        Assert.IsType<ContentResult>(await Api.UpdateChannel(fire.Id!.Value, fire));
    }

    [Fact]
    public async Task OneReceiverCall_IsDescribedByTheSingleFields()
    {
        _radio.Receive(0);
        await Until(() => _both.GetState().Status == "RECEIVING", "the radio's call shows");
        var state = _both.GetState();
        Assert.Equal("POLICE", state.CurrentChannel!.AlphaTag);
        Assert.Null(state.ParallelChannels);
        Assert.Equal((8, "RTL2838 + DM-1701"), (state.Squelch, state.DeviceName));

        var device = state.Devices!.Single(d => d.Role == CombinedRadioSource.RadioRole);
        Assert.True(device.IsHardwareConnected);
        Assert.Equal(4, device.Frequencies.Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CallsOnBoth_AreListedTogether(bool fastScan)
    {
        var uhf = new Channel(460.1, "UHF", "", "NFM");
        _sdrState = fastScan
            ? _sdrState with { Status = "RECEIVING", ParallelChannels = new[] { new ParallelChannelState(uhf, true, -20, true) } }
            : _sdrState with { Status = "RECEIVING", CurrentChannel = uhf, SignalStrength = 80, CurrentSignalDb = -26.4 };
        _radio.Receive(0);
        await Until(() => _both.GetState().ParallelChannels?.Length == 2, "both are listed");
        var live = _both.GetState().ParallelChannels!;
        Assert.All(live, p => Assert.True(p.IsActive));
        Assert.All(live, p => Assert.InRange(p.SignalStrength, -60, -10));
        Assert.Equal(-80d, live.Single(p => p.Channel.AlphaTag == "POLICE").CurrentSignalDb);
        Assert.Equal(fastScan ? -20d : -26.4, live.Single(p => p.Channel.AlphaTag == "UHF").CurrentSignalDb);
        Assert.Equal(new[] { "POLICE", "UHF" }, live.Select(p => p.Channel.AlphaTag).Order());
        Assert.Equal(CombinedRadioSource.RadioDeviceId, live.Single(p => p.Channel.AlphaTag == "POLICE").DeviceId);
    }

    [Fact]
    public async Task Hold_GoesToTheChannelsReceiver_AndReleasesTheOther()
    {
        _both.HoldFrequency(Fire);
        await Until(() => _both.GetState().ManualHoldFrequency == Fire, "the radio holds");
        _sdr.Verify(s => s.HoldFrequency(It.IsAny<double>()), Times.Never);

        _both.HoldFrequency(460.1);
        _sdr.Verify(s => s.HoldFrequency(460.1), Times.Once);
        await Until(() => _dm1701.GetState().ManualHoldFrequency == null && _radio.Scan == "zone", "the radio scans again");

        _both.AvoidFrequency(460.1, 5);
        _both.AvoidFrequency(Fire, 5);
        _sdr.Verify(s => s.AvoidFrequency(It.IsAny<double>(), 5), Times.Once);
    }

    [Fact]
    public async Task ReleasingTheSdrsHold_DoesNotCutTheRadiosCall()
    {
        _sdrState = _sdrState with { Status = "MONITORING", ManualHoldFrequency = 460.1 };
        _radio.Receive(0);
        _radio.SendAudio(1);
        await Until(() => _dm1701.GetState().Status == "RECEIVING", "the radio receives");
        _both.ResumeScan();
        _sdr.Verify(s => s.ResumeScan(), Times.Once);
        await Task.Delay(300);
        _recording.Verify(r => r.StopParallelRecording(It.IsAny<double>(), It.IsAny<string?>()), Times.Never);
    }

    [Fact]
    public async Task RadioAudio_GoesThroughTheMixer_AndEachLogIsPassedOnOnce()
    {
        int mixed = 0, direct = 0, logs = 0;
        _mixer.OnAudio += c => { if (c.Pcm.Length > 0) mixed++; };
        _both.OnAudio += _ => direct++;
        _radio.Receive(0);
        _radio.SendAudio(5);
        await Until(() => _mixer.QueuedSamples(-1) == 5 * 960, "the audio is queued");
        _mixer.Tick();
        Assert.Equal((1, 0), (mixed, direct));

        _both.OnNewLog += _ => logs++;
        var log = new CallLog();
        _recording.Raise(r => r.OnNewLog += null, log);
        _sdr.Raise(s => s.OnNewLog += null, log);
        Assert.Equal(1, logs);
    }

    [Fact]
    public async Task ChannelAudio_ComesFromBothReceivers_NamedByReceiver()
    {
        var heard = new System.Collections.Concurrent.ConcurrentQueue<SoloChannel>();
        _both.OnChannelAudio += (channel, _) => heard.Enqueue(channel);
        _sdr.Raise(s => s.OnChannelAudio += null, SoloChannel.Of("SDR", 460.1), AudioChunk.Mono48k(new byte[1920]));
        Assert.Equal([SoloChannel.Of("SDR", 460.1)], heard);

        _radio.Receive(0);
        _radio.SendAudio(1);
        await Until(() => heard.Count > 1, "the radio's audio is passed on");
        Assert.Equal(SoloChannel.Of("DM1701", _dm1701.GetState().CurrentChannel!.Frequency), heard.Last());
    }

    [Fact]
    public async Task Stop_HandsTheRadioBack()
    {
        _both.Stop();
        await Until(() => !_radio.TransmitBlocked, "transmitting is allowed again");
        _sdr.Verify(s => s.Stop(), Times.Once);
    }

    [Fact]
    public void ReceiverApi_HasTheZonesAndTheSdr()
    {
        var info = new ReceiverController(_both).Get();
        Assert.Equal(("DM-1701", false, true, 2), (info.Name, info.IsSdr, info.HasSdr, info.Zones.Count));
    }

    [Theory]
    [InlineData("DM1701", true, false)]
    [InlineData("RTL-SDR", false, true)]
    [InlineData("Mock", false, true)]
    [InlineData("DM1701+RTL-SDR", true, true)]
    public void Provider_SaysWhichReceiversRun(string provider, bool radio, bool sdr) =>
        Assert.Equal(new ReceiverSetup(radio, sdr), ReceiverSetup.From(provider));
}
