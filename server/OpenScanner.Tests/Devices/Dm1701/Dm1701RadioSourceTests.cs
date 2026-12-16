using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using OpenScanner.Server;
using OpenScanner.Server.Controllers;
using OpenScanner.Server.Devices.Dm1701;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;
using OpenScanner.Server.Services;

namespace OpenScanner.Tests;

/// <summary>The DM-1701 source against a fake radio, with a real database and a mocked recorder.</summary>
public sealed class Dm1701RadioSourceTests : IAsyncLifetime
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"openscanner_dm1701_{Guid.NewGuid():N}.db");
    private readonly FakeDm1701 _radio = new();
    private readonly Mock<IRecordingService> _recording = new();
    private readonly Database _db;
    private readonly ChannelService _channels;
    private readonly Dm1701RadioSource _source;
    private int _audioBytes;

    public Dm1701RadioSourceTests()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = $"Data Source={_dbPath}",
        }).Build();
        _db = new Database(config, NullLogger<Database>.Instance);
        _channels = new ChannelService(_db, NullLogger<ChannelService>.Instance);
        _source = new Dm1701RadioSource(
            _radio, new Dm1701ChannelSync(_db), new ToneDetector(_db, NullLogger<ToneDetector>.Instance),
            new Mdc1200Decoder(NullLogger<Mdc1200Decoder>.Instance), _db, _recording.Object, _channels,
            TimeProvider.System, NullLogger<Dm1701RadioSource>.Instance);
        _source.OnAudio += chunk => Interlocked.Add(ref _audioBytes, chunk.Pcm.Length);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _source.StopAsync(CancellationToken.None);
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

    /// <summary>Gives the first zone more channels, so avoiding one leaves something to scan.</summary>
    private void AddChannels(int count) => _radio.Zones[0] = ("HOME", _radio.Zones[0].Channels.Concat(
        Enumerable.Range(0, count).Select(i => new FakeDm1701.RadioChannel($"X{i}", 150_000_000 + i * 100_000, "fm"))).ToArray());

    /// <summary>What the Avoid button does.</summary>
    private async Task SetAvoid(bool avoid, params string[] names)
    {
        foreach (var channel in (await _db.GetAllChannelsAsync()).Where(c => names.Contains(c.AlphaTag)))
        {
            channel.Avoid = avoid;
            await _db.UpdateChannelAsync(channel);
        }
        _source.ReloadChannels();
    }

    private async Task StartScanning(int channels = 2)
    {
        await _source.StartAsync(CancellationToken.None);
        await Until(() => _source.GetState().Status == "SCANNING" && _radio.Scan == "zone" && _channels.Channels.Count == channels, "it scans");
    }

    private int Count(string command) => _radio.Commands.Count(c => c == command);

    [Fact]
    public async Task BlocksTransmitBeforeAnythingElse_AndReleasesItWhenStopped()
    {
        await StartScanning();
        Assert.Equal("block True", _radio.Commands.First());
        Assert.True(_radio.TransmitBlocked);

        _source.Stop();
        await Until(() => _radio.Commands.Last() == "block False", "the block is released");
        Assert.Equal("off", _radio.Scan);

        _source.Start();
        await Until(() => _radio.Scan == "zone" && _radio.TransmitBlocked, "it scans again, blocked");
    }

    [Fact]
    public async Task DoesNotScan_WhenTheRadioDoesNotConfirmTheBlock()
    {
        _radio.IgnoreTransmitBlock = true;
        await _source.StartAsync(CancellationToken.None);
        await Until(() => _radio.Connections >= 2, "it tried twice");
        Assert.DoesNotContain("scan Zone", _radio.Commands);
        Assert.False(_source.GetState().IsHardwareConnected);
    }

    [Fact]
    public async Task ChannelList_IsTheZonesChannels()
    {
        await StartScanning();
        Assert.Equal(new[] { "HOME", "WORK" }, _source.Zones);
        Assert.Equal(0, _source.CurrentZone);

        var channels = (await _db.GetAllChannelsAsync()).ToDictionary(c => c.AlphaTag);
        Assert.Equal("P25", channels["POLICE"].Mode);
        Assert.Equal(155.0325, channels["POLICE"].Frequency);
        Assert.Equal(("NFM", "156.7"), (channels["FIRE"].Mode, channels["FIRE"].Tone));
    }

    [Fact]
    public async Task ChangingZone_KeepsWhatTheUserAdded_AndIsRemembered()
    {
        await StartScanning();
        var police = (await _db.GetAllChannelsAsync()).Single(c => c.AlphaTag == "POLICE");
        (police.City, police.Avoid) = ("Springfield", true);
        await _db.UpdateChannelAsync(police);

        Assert.True(await _source.SetZoneAsync(1));
        var work = (await _db.GetAllChannelsAsync()).ToList();
        Assert.Equal(new[] { 154.28, 158.4 }, work.Select(c => c.Frequency).Order());     // two channels share 158.4
        Assert.Equal((1, 9), (work.Single(c => c.Mode == "DMR").DmrSlot, work.Single(c => c.Mode == "DMR").DmrColorCode));
        Assert.Equal("WORK", await _db.GetSettingAsync(Dm1701RadioSource.ZoneSetting));

        Assert.True(await _source.SetZoneAsync(0));
        police = (await _db.GetAllChannelsAsync()).Single(c => c.AlphaTag == "POLICE");
        Assert.Equal(("Springfield", true), (police.City, police.Avoid));
        Assert.False(await _source.SetZoneAsync(2));
    }

    [Fact]
    public async Task AnSdrsChannels_AreLeftAlone()
    {
        await _db.AddChannelAsync(new Channel(460.1, "SDR channel", "mine", "NFM"));
        await StartScanning(3);
        await _source.SetZoneAsync(1);
        Assert.Equal(("mine", false), ((await Listed("SDR channel")).Description, (await Listed("SDR channel")).IsOnRadio));
        Assert.True((await Listed("FIRE")).IsOnRadio);
    }

    [Fact]
    public async Task Call_IsRecordedOnItsChannel_WithAudioThatCameBeforeTheStatus()
    {
        await StartScanning();
        _radio.CallView["p25.rx"] = 1;
        _radio.CallView["p25.played"] = 1;
        _radio.CallView["p25.src"] = 1234;
        _radio.CallView["p25.dst"] = 100;

        _radio.SendAudio(5);
        _radio.Receive(0);
        _radio.SendAudio(5);

        await Until(() => _source.GetState() is { Status: "RECEIVING", SourceID: 1234, TargetID: 100 }, "the call shows with its IDs");
        Assert.Equal("POLICE", _source.GetState().CurrentChannel!.AlphaTag);
        Assert.Equal(10 * 1920, _audioBytes);
        _recording.Verify(r => r.StartParallelRecording(It.Is<Channel>(c => c.AlphaTag == "POLICE"), null, null, It.IsAny<LinkedList<byte[]>?>()), Times.Once);
        _recording.Verify(r => r.ProcessAudio(155.0325, It.Is<byte[]>(b => b.Length == 1920)), Times.Exactly(10));
        _recording.Verify(r => r.UpdateSourceTarget(155.0325, 1234, 100));

        // A pause shorter than the hang stays in the same recording.
        _radio.Receive(0, receiving: false);
        await Task.Delay(500);
        _radio.Receive(0);
        _radio.SendAudio(1);
        _radio.Receive(0, receiving: false);
        _recording.Verify(r => r.StopParallelRecording(It.IsAny<double>(), It.IsAny<string?>()), Times.Never);

        await Until(() => _source.GetState().Status == "SCANNING", "the call ends");
        _recording.Verify(r => r.StopParallelRecording(155.0325, null), Times.Once);
        _recording.Verify(r => r.StartParallelRecording(It.IsAny<Channel>(), It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<LinkedList<byte[]>?>()), Times.Once);
    }

    [Fact]
    public async Task CallOnAnotherChannel_EndsTheFirstRecording()
    {
        await StartScanning();
        _radio.Receive(0);
        _radio.SendAudio(1);
        _radio.Receive(1);
        _radio.SendAudio(1);
        await Until(() => _source.GetState().CurrentChannel?.AlphaTag == "FIRE", "the second call shows");
        _recording.Verify(r => r.StopParallelRecording(155.0325, null), Times.Once);
        await Until(() => _audioBytes == 2 * 1920, "both are played");
    }

    [Fact]
    public async Task MutedGroupRecordsWithoutLiveOrReconnectAudio()
    {
        await StartScanning();
        var police = (await _db.GetAllChannelsAsync()).Single(c => c.AlphaTag == "POLICE");
        police.Tag = "Dispatch";
        await _db.UpdateChannelAsync(police);
        var api = new MutesController(_db);
        api.Group(new("dispatch", true));
        _radio.Receive(0);
        _radio.SendAudio(3);
        await Until(() => _recording.Invocations.Count(i => i.Method.Name == "ProcessAudio") == 3, "audio reaches recorder");
        Assert.Equal("RECEIVING", _source.GetState().Status);
        Assert.Equal(0, _audioBytes);
        Assert.Empty(_source.GetPreRollBuffer());
        api.Group(new("dispatch", false));
        _radio.SendAudio(1);
        await Until(() => _audioBytes == 1920, "live audio resumes during the same call");
        _recording.Verify(r => r.StartParallelRecording(It.IsAny<Channel>(), null, null, It.IsAny<LinkedList<byte[]>?>()), Times.Once);
    }

    [Fact]
    public async Task ChannelsSharingAFrequency_KeepTheirOwnNames()
    {
        await StartScanning();
        await _source.SetZoneAsync(1);
        _radio.Receive(1);
        await Until(() => _source.GetState().Status == "RECEIVING", "the call shows");
        Assert.Equal(("DMR FM", "NFM"), (_source.GetState().CurrentChannel!.AlphaTag, _source.GetState().CurrentChannel!.Mode));
    }

    [Fact]
    public async Task AvoidedChannel_IsSkippedAndSilent_UntilTheAvoidEnds()
    {
        AddChannels(2);
        await StartScanning(4);
        // Keep the avoid active while CI schedules the radio event and the skip.
        // Expire it explicitly after checking the skip, so the test does not race
        // a short wall-clock timeout under load.
        _source.AvoidFrequency(154.28, 30);
        int starts = Count("scan Zone");
        _radio.SendAudio(3);
        _radio.Receive(1);
        // The sweep and the receiving status can both request a skip. The radio
        // can also receive retries until we report that the signal has ended.
        await Until(() => _radio.Skipped.ContainsKey(1), "the FIRE channel is skipped");
        Assert.Equal(0, _audioBytes);
        Assert.Equal("SCANNING", _source.GetState().Status);

        _source.AvoidFrequency(154.28, 0.1);
        _radio.Receive(0, receiving: false);
        await Until(() => Count("scan Zone") > starts, "the scan restarts with the channel back in it");
        Assert.Equal(0, _audioBytes); // Includes all audio queued before the status was processed.
    }

    [Fact]
    public async Task AvoidButton_TakesChannelsOutOfTheScan_AndBackIn()
    {
        AddChannels(4);
        _radio.Moving = true;
        await StartScanning(6);
        await SetAvoid(true, "FIRE", "X0", "X2");
        await Until(() => _radio.Skipped.Keys.Order().SequenceEqual(new[] { 1, 2, 4 }), "exactly the avoided channels are skipped", 20);

        _radio.Visited.Clear();
        await Task.Delay(1000);
        for (int i = 0; i < 20; i++) { _radio.SendStatus(); await Task.Delay(60); }
        Assert.DoesNotContain(1, _radio.Visited.Keys);

        await SetAvoid(false, "X0");
        await Until(() => _radio.Skipped.Keys.Order().SequenceEqual(new[] { 1, 4 }), "the channel is scanned again", 20);
    }

    [Fact]
    public async Task AvoidButton_EndsTheCallOnThatChannel()
    {
        AddChannels(2);
        await StartScanning(4);
        _radio.Receive(1);
        _radio.SendAudio(1);
        await Until(() => _source.GetState().Status == "RECEIVING", "the call shows");
        await SetAvoid(true, "FIRE");
        await Until(() => _source.GetState().Status == "SCANNING" && Count("scan Skip") == 1, "the call is cut and skipped");
        _recording.Verify(r => r.StopParallelRecording(154.28, null), Times.Once);
    }

    [Fact]
    public async Task AvoidingAllButOne_StaysOnThatChannel()
    {
        await StartScanning();
        await SetAvoid(true, "POLICE");
        await Until(() => _radio is { Scan: "off", Position: 1 }, "it stays on the other channel");
        _radio.Receive(1);
        await Until(() => _source.GetState().CurrentChannel?.AlphaTag == "FIRE", "it still receives");
        _radio.Receive(1, receiving: false);
        await SetAvoid(false, "POLICE");
        await Until(() => _radio.Scan == "zone", "it scans again");
    }

    [Fact]
    public async Task HoldAndResume_SteerTheRadio()
    {
        await StartScanning();
        _source.HoldFrequency(154.28);
        await Until(() => _source.GetState() is { Status: "MONITORING", ManualHoldFrequency: 154.28 }, "it holds");
        Assert.Equal((0, 1, "off"), (_radio.Zone, _radio.Position, _radio.Scan));

        _source.ResumeScan();
        await Until(() => _radio.Scan == "zone" && _source.GetState() is { Status: "SCANNING", ManualHoldFrequency: null }, "it scans");
    }

    [Fact]
    public async Task HoldingTheChannelBeingReceived_DoesNotCutTheCall()
    {
        await StartScanning();
        _radio.Receive(1);
        _radio.SendAudio(1);
        await Until(() => _source.GetState().Status == "RECEIVING", "the call shows");
        _source.HoldFrequency(154.28);
        await Until(() => _source.GetState().Status == "MONITORING", "it holds");
        _recording.Verify(r => r.StopParallelRecording(It.IsAny<double>(), It.IsAny<string?>()), Times.Never);
    }

    [Fact]
    public async Task LostRadio_EndsTheRecording_AndReconnectsBlocked()
    {
        await StartScanning();
        _radio.Receive(1);
        _radio.SendAudio(1);
        await Until(() => _source.GetState().Status == "RECEIVING", "the call shows");

        _radio.TransmitBlocked = false;     // a restarted radio has forgotten the block
        _radio.Drop();
        await Until(() => _radio.Connections == 2 && _radio.Scan == "zone" && _source.GetState().Status == "SCANNING", "it reconnects");
        Assert.True(_radio.TransmitBlocked);
        Assert.Equal(1, _source.GetDiagnostics().RestartCount);
        _recording.Verify(r => r.StopParallelRecording(154.28, null), Times.Once);
    }

    [Fact]
    public async Task ChannelsEditedOnTheRadio_AreReadAgain()
    {
        await StartScanning();
        _radio.SendStatus();
        _radio.Zones[0] = ("HOME", new[] { new FakeDm1701.RadioChannel("NEW", 151_000_000, "fm") });
        _radio.Position = 0;
        _radio.CodeplugEdits++;
        _radio.SendStatus();
        await Until(() => _channels.Channels is [{ AlphaTag: "NEW" }], "the new channel is listed");
    }

    private async Task<Channel> Listed(string name) => (await _db.GetAllChannelsAsync()).Single(c => c.AlphaTag == name);

    private ScannerController Api => new(_db, _source);

    [Fact]
    public async Task AddedChannel_IsStoredOnTheRadio_ReceiveOnly_AndScanned()
    {
        await StartScanning();
        var result = await Api.AddChannel(new Channel(151.04, "DPW", "Public works", "NFM") { Tone = "97.40", City = "Salem" });
        Assert.IsType<Microsoft.AspNetCore.Mvc.CreatedAtActionResult>(result);

        Assert.Equal(new[] { 1, 2, 6 }, _radio.Codeplug!.Members(0));
        Assert.True(_radio.Codeplug.ReceiveOnly(6));
        var dpw = await Listed("DPW");
        Assert.Equal(("97.4", "Public works", "Salem"), (dpw.Tone, dpw.Description, dpw.City));
        Assert.Equal("zone", _radio.Scan);
        Assert.True(_radio.TransmitBlocked);
        Assert.Equal(1, _radio.Connections);
    }

    [Fact]
    public async Task AddedP25Channel_IsMarkedAsP25_WithItsNac()
    {
        await StartScanning();
        await Api.AddChannel(new Channel(155.8875, "SFD", "", "P25") { Tone = "117" });
        Assert.Equal(("P25", "117"), ((await Listed("SFD")).Mode, (await Listed("SFD")).Tone));
        Assert.Equal(0, _radio.Codeplug!.Tags[6][4] & 1);      // no transmitting
    }

    [Fact]
    public async Task RenamedP25Channel_StaysP25_AndKeepsTransmit()
    {
        await StartScanning();
        var police = await Listed("POLICE");
        Assert.Equal("117", police.Tone);
        police.AlphaTag = "SPD";
        Assert.IsType<Microsoft.AspNetCore.Mvc.OkResult>(await Api.UpdateChannel(police.Id!.Value, police));
        Assert.Equal(("P25", "117"), ((await Listed("SPD")).Mode, (await Listed("SPD")).Tone));
        Assert.Equal(1, _radio.Codeplug!.Tags[1][4] & 1);
    }

    [Fact]
    public async Task NewFrequency_KeepsTheNotes_AndMakesTheChannelReceiveOnly()
    {
        await StartScanning();
        var fire = await Listed("FIRE");
        (fire.Frequency, fire.Description) = (154.295, "Fireground");
        await Api.UpdateChannel(fire.Id!.Value, fire);
        Assert.Equal((154.295, "Fireground"), ((await Listed("FIRE")).Frequency, (await Listed("FIRE")).Description));
        Assert.True(_radio.Codeplug!.ReceiveOnly(2));
    }

    [Fact]
    public async Task NotesAndAvoid_DoNotWriteToTheRadio()
    {
        await StartScanning();
        var fire = await Listed("FIRE");
        (fire.Avoid, fire.Description) = (true, "Fireground");
        await Api.UpdateChannel(fire.Id!.Value, fire);
        Assert.Equal(0, Count("write"));
        Assert.True((await Listed("FIRE")).Avoid);
    }

    [Fact]
    public async Task DeletedChannel_LeavesTheRadio_ButNotTheLastOneOfAZone()
    {
        await StartScanning();
        await Api.DeleteChannel((await Listed("POLICE")).Id!.Value);
        Assert.Equal("FIRE", Assert.Single(await _db.GetAllChannelsAsync()).AlphaTag);
        Assert.False(_radio.Codeplug!.Used(1));
        Assert.False(_radio.Codeplug.Tags.ContainsKey(1));

        var refused = Assert.IsType<Microsoft.AspNetCore.Mvc.ContentResult>(await Api.DeleteChannel((await Listed("FIRE")).Id!.Value));
        Assert.Equal((400, "A zone needs at least one channel."), (refused.StatusCode, refused.Content));
    }

    [Theory]
    [InlineData(154.28, "AGAIN", "", "already on that frequency")]
    [InlineData(100.1, "BROADCAST", "", "136-174")]
    [InlineData(151.04, "SEVENTEEN LETTERS", "", "names of 1 to 16")]
    [InlineData(151.04, "TONE", "PL 32", "CTCSS")]
    public async Task ChannelTheRadioCannotTake_IsRefusedWithAReason(double mhz, string name, string tone, string reason)
    {
        await StartScanning();
        var refused = Assert.IsType<Microsoft.AspNetCore.Mvc.ContentResult>(await Api.AddChannel(new Channel(mhz, name, "", "NFM") { Tone = tone }));
        Assert.Contains(reason, refused.Content);
        Assert.Equal(0, Count("write"));
        Assert.Equal(1, _radio.Connections);
    }

    [Fact]
    public async Task FailedModeMark_PutsTheChannelsBack()
    {
        await StartScanning();
        var before = new FakeCodeplug(_radio.Zones);
        _radio.Codeplug = new FakeCodeplug(_radio.Zones) { FailTags = true };
        Assert.IsType<Microsoft.AspNetCore.Mvc.ContentResult>(await Api.AddChannel(new Channel(155.8875, "SFD", "", "P25")));
        Assert.Equal(before.Image, _radio.Codeplug.Image);
        await Until(() => _radio.Connections == 2 && _radio.Scan == "zone", "it reads the radio again");
    }

    [Fact]
    public async Task ReceiverApi_DescribesTheRadio_AndAnSdr()
    {
        await StartScanning();
        var info = new ReceiverController(_source).Get();
        Assert.Equal(("DM-1701", false, 0), (info.Name, info.IsSdr, info.Zone));
        Assert.Equal(2, info.Zones.Count);

        var sdr = new ReceiverController(new Mock<IRadioSource>().Object);
        Assert.True(sdr.Get().IsSdr);
        Assert.IsType<Microsoft.AspNetCore.Mvc.NotFoundResult>(await sdr.SetZone(new ZoneRequest(0)));
    }
}
