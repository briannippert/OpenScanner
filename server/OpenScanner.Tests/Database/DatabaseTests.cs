using Dapper;
using OpenScanner.Server;
using OpenScanner.Server.Decoders;
using OpenScanner.Server.Models;
using OpenScanner.Server.Services;
using OpenScanner.Server.Interfaces;
using Xunit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;

namespace OpenScanner.Tests;

public class DatabaseTests : IDisposable
{
    private readonly string _testDbPath;
    private readonly Database _db;

    public DatabaseTests()
    {
        _testDbPath = Path.Combine(Path.GetTempPath(), $"openscanner_test_{Guid.NewGuid()}.db");
        
        var inMemorySettings = new Dictionary<string, string?> {
            {"ConnectionStrings:DefaultConnection", $"Data Source={_testDbPath}"}
        };

        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(inMemorySettings)
            .Build();

        var loggerMock = new Mock<ILogger<Database>>();

        _db = new Database(configuration, loggerMock.Object);
    }

    [Fact]
    public async Task TenCodeOverrides_SaveReplaceAndDelete()
    {
        await _db.SaveTenCodeOverrideAsync(new() { State = "NH", Code = "50", Meaning = "Homicide" });
        await _db.SaveTenCodeOverrideAsync(new() { State = "MA", Code = "50", Meaning = "Accident" });
        await _db.SaveTenCodeOverrideAsync(new() { State = "NH", Code = "50", Hidden = true });

        var all = (await _db.GetTenCodeOverridesAsync()).ToList();
        Assert.Equal(2, all.Count);
        var nh = Assert.Single(all, o => o.State == "NH");
        Assert.True(nh.Hidden);
        Assert.Equal("", nh.Meaning);

        await _db.DeleteTenCodeOverrideAsync("NH", "50");
        Assert.Equal("MA", Assert.Single(await _db.GetTenCodeOverridesAsync()).State);
    }

    [Fact]
    public async Task TenCodeOverrides_AddedToAnExistingDatabase()
    {
        // A database from before the feature: no table, but data that must survive.
        using (var conn = _db.GetConnection()) conn.Execute("DROP TABLE ten_code_overrides");
        await _db.SetSettingAsync("PowerDmsDepartment", "kept");

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = $"Data Source={_testDbPath}",
        }).Build();
        var upgraded = new Database(configuration, new Mock<ILogger<Database>>().Object);

        await upgraded.SaveTenCodeOverrideAsync(new() { State = "NH", Code = "4", Meaning = "Repeat" });
        Assert.Single(await upgraded.GetTenCodeOverridesAsync());
        Assert.Equal("kept", await upgraded.GetSettingAsync("PowerDmsDepartment"));
    }

    [Fact]
    public async Task ScanGroupMuteFollowsMembershipAndSurvivesRename()
    {
        using var conn = _db.GetConnection();
        var id = conn.ExecuteScalar<int>("INSERT INTO scan_groups(name) VALUES ('County') RETURNING id");
        var api = new OpenScanner.Server.Controllers.MutesController(_db);
        api.ScanGroup(id, new(true));
        var member = new Channel(155, "Dispatch", "") { GroupId = id };
        member.Id = await _db.AddChannelAsync(member);
        Assert.True(_db.Mutes.IsMuted(member));
        conn.Execute("UPDATE scan_groups SET name='City' WHERE id=@id", new { id });
        _db.Mutes.Refresh();
        Assert.True(_db.Mutes.IsMuted(member));
        member.GroupId = null;
        await _db.UpdateChannelAsync(member);
        Assert.False(_db.Mutes.IsMuted(member));
    }

    [Fact]
    public async Task LiveMutesAreIndependentAndFollowTagChanges()
    {
        var api = new OpenScanner.Server.Controllers.MutesController(_db);
        var channel = new Channel(155, "Dispatch", "", tag: " Fire ");
        channel.Id = await _db.AddChannelAsync(channel);
        api.Group(new("fire", true));
        Assert.True((await _db.GetAllChannelsAsync()).Single().EffectiveMuted);
        var other = new Channel(156, "Other", "", tag: "FIRE");
        other.Id = await _db.AddChannelAsync(other);
        Assert.True(_db.Mutes.IsMuted(other));
        api.Channel(channel.Id.Value, new(true));
        api.Group(new("Fire", false));
        Assert.True(_db.Mutes.IsMuted(channel));
        Assert.False(_db.Mutes.IsMuted(other));
        api.Group(new("Fire", true));
        other.Tag = "EMS";
        await _db.UpdateChannelAsync(other);
        Assert.False(_db.Mutes.IsMuted(other));
        var restored = new LiveAudioMuteService(_db);
        restored.Refresh();
        Assert.True(restored.IsMuted(channel));
        Assert.Contains(channel.Id.Value, restored.Current.ChannelIds);
        await api.Clear();
        Assert.All(await _db.GetAllChannelsAsync(), c => Assert.False(c.Muted || c.EffectiveMuted || c.Avoid));
    }

    [Fact]
    public async Task NfmNoiseReductionFollowsSavedSetting()
    {
        IDatabase database = _db;
        Assert.Equal("off", database.NfmNoiseReduction);
        await database.SetSettingAsync("NfmNoiseReduction", "moderate");
        Assert.Equal("moderate", database.NfmNoiseReduction);
        Assert.Equal("moderate", await database.GetSettingAsync("NfmNoiseReduction"));
    }

    [Fact]
    public async Task DmrPacketReachesMapWithoutTriggeringVoice()
    {
        using var store = new RadioDataStore(_db, Mock.Of<ILogger<RadioDataStore>>());
        var decoder = new DMR(Mock.Of<ILogger<DMR>>(), store);
        decoder.SetChannel(new Channel { Mode = "DMR", Frequency = 451, AlphaTag = "Dispatch", DmrColorCode = 3 });
        var voice = false;
        decoder.OnActivity += (_, _, _) => voice = true;
        decoder.ParseLine("12:34:56 Sync: +DMR slot1 [slot2] | Color Code=03 | R12U");
        decoder.ParseLine(" SRC(24): 00000123; IP: 010.000.000.123;");
        decoder.ParseLine(" DST(24): 00000456; IP: 010.000.001.200;");
        decoder.ParseLine(" UDP Protocol; Datagram Len: 42; UDP Checksum: 1234; LRRP;");
        decoder.ParseLine(" Lat: 40.12345 Lon: -71.54321 (40.12345, -71.54321)");
        Assert.False(voice);
        await store.StartAsync(default);
        try
        {
            var api = new OpenScanner.Server.Controllers.RadioDataController(_db);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (true)
            {
                var result = Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(await api.GetDmr(true));
                var rows = System.Text.Json.JsonSerializer.SerializeToElement(result.Value);
                if (rows.GetArrayLength() > 0)
                {
                    Assert.Equal(123, rows[0].GetProperty("unitId").GetInt32());
                    Assert.Equal(2, rows[0].GetProperty("slot").GetInt32());
                    Assert.Equal(-71.54321, rows[0].GetProperty("lon").GetDouble());
                    break;
                }
                await Task.Delay(25, timeout.Token);
            }
        }
        finally { await store.StopAsync(default); }
    }

    [Fact]
    public async Task P25ReportsAreSeparateFromAudioAndCanBeFilteredByLocation()
    {
        var store = new RadioDataStore(_db, Mock.Of<ILogger<RadioDataStore>>());
        var report = new RadioReport("2026-02-01T10:00:00Z", 155, "Test", "827", "GPS", "Last fix", 42, "SRC", 40, -70);
        store.Save(report);
        store.Save(report with { Protocol = "DMR", ColorCode = 3, Slot = 2, Nac = "", Detail = "LRRP" });
        store.Save(report with { Kind = "Error", Lat = null, Lon = null });
        var api = new OpenScanner.Server.Controllers.RadioDataController(_db);
        var result = Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(await api.Get(true));
        var rows = System.Text.Json.JsonSerializer.SerializeToElement(result.Value);
        Assert.Equal(1, rows.GetArrayLength());
        Assert.Equal(42, rows[0].GetProperty("unitId").GetInt32());
        Assert.Equal("Test", rows[0].GetProperty("alphaTag").GetString());
        var dmr = Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(await api.GetDmr(true));
        var fixes = System.Text.Json.JsonSerializer.SerializeToElement(dmr.Value);
        Assert.Equal(1, fixes.GetArrayLength());
        Assert.Equal(3, fixes[0].GetProperty("colorCode").GetInt32());
        Assert.Equal(2, fixes[0].GetProperty("slot").GetInt32());
        Assert.Empty(await _db.GetRadioEventsAsync());
        Assert.Empty(await _db.GetHistoryAsync(10));
    }

    [Fact]
    public async Task ScanGroup_CreateAndList_RoundTrips()
    {
        var radio = new Mock<IRadioSource>();
        var controller = new OpenScanner.Server.Controllers.ScanGroupsController(_db, radio.Object);
        await controller.Create(new OpenScanner.Server.Controllers.ScanGroupInput("Dispatch", false));
        var group = Assert.Single(await controller.List());
        Assert.Equal("Dispatch", group.Name);
        Assert.False(group.Avoid);
        Assert.True(group.Id > 0);
    }

    [Fact]
    public async Task ReceiveToneAndPagingScopeRoundTrip()
    {
        var channel = new Channel(155.955, "Test", "", "NFM") { CtcssHz = 136.5 };
        channel.Id = await _db.AddChannelAsync(channel);
        Assert.Equal(136.5, Assert.Single(await _db.GetAllChannelsAsync()).CtcssHz);
        channel.CtcssHz = null;
        await _db.UpdateChannelAsync(channel);
        Assert.Null(Assert.Single(await _db.GetAllChannelsAsync()).CtcssHz);
        var page = new FireToneSet { Name = "Hudson", ChannelFrequency = 155.955, FrequencyA = 1010.5 };
        page.Id = await _db.AddFireToneAsync(page);
        Assert.Equal(155.955, Assert.Single(await _db.GetAllFireTonesAsync()).ChannelFrequency);
        page.ChannelFrequency = null;
        await _db.UpdateFireToneAsync(page);
        Assert.Null(Assert.Single(await _db.GetAllFireTonesAsync()).ChannelFrequency);
    }

    [Fact]
    public async Task FreshInstall_ShouldHaveNoDefaultChannels()
    {
        var channels = await _db.GetAllChannelsAsync();
        Assert.Empty(channels);
    }

    [Fact]
    public async Task AddChannel_ShouldReturnIdAndBePersisted()
    {
        var channel = new Channel(162.400, "NOAA Weather", "Weather radio");
        var id = await _db.AddChannelAsync(channel);

        Assert.True(id > 0);
        var channels = await _db.GetAllChannelsAsync();
        Assert.Contains(channels, c => c.Frequency == 162.400 && c.AlphaTag == "NOAA Weather");
    }

    [Fact]
    public async Task P25Phase2Settings_RoundTripAndCanBeCleared()
    {
        var channel = new Channel(155, "Test", "", "P25") { P25Phase = 2, P25Slot = 1, P25Wacn = "BEE00", P25SystemId = "2D1", P25Trunking = true, P25Talkgroups = "100, 200" };
        channel.Id = await _db.AddChannelAsync(channel);
        var saved = (await _db.GetChannelByFrequencyAsync(155))!;
        Assert.Equal((2, 1, "BEE00", "2D1"), (saved.P25Phase, saved.P25Slot, saved.P25Wacn, saved.P25SystemId));

        Assert.Equal((true, "100, 200"), (saved.P25Trunking, saved.P25Talkgroups));

        channel.P25Phase = channel.P25Slot = null;
        channel.P25Wacn = channel.P25SystemId = channel.P25Talkgroups = null;
        channel.P25Trunking = false;
        await _db.UpdateChannelAsync(channel);
        saved = (await _db.GetAllChannelsAsync()).Single(c => c.Id == channel.Id);
        Assert.Equal((null, null, null, null), (saved.P25Phase, saved.P25Slot, saved.P25Wacn, saved.P25SystemId));
        Assert.Equal((false, null), (saved.P25Trunking, saved.P25Talkgroups));
    }

    [Fact]
    public async Task P25Demodulation_RoundTripsAndCanBeCleared()
    {
        var channel = new Channel(155, "Test", "", "P25") { P25Demodulation = "lsm", Bandwidth = "p25-narrow" };
        channel.Id = await _db.AddChannelAsync(channel);
        Assert.Equal("lsm", (await _db.GetChannelByFrequencyAsync(155))?.P25Demodulation);
        Assert.Equal("p25-narrow", (await _db.GetChannelByFrequencyAsync(155))?.Bandwidth);
        channel.Bandwidth = null;
        channel.P25Demodulation = null;
        await _db.UpdateChannelAsync(channel);
        var saved = Assert.Single(await _db.GetAllChannelsAsync());
        Assert.Null(saved.P25Demodulation);
        Assert.Null(saved.Bandwidth);
    }

    [Fact]
    public async Task UpdateChannel_ShouldReflectChanges()
    {
        var channel = new Channel(155.000, "Old Tag", "Old Desc");
        var id = await _db.AddChannelAsync(channel);
        var updated = new Channel(155.000, "New Tag", "New Desc") { Id = id };

        await _db.UpdateChannelAsync(updated);

        var channels = await _db.GetAllChannelsAsync();
        var c = channels.First(x => x.Id == id);
        Assert.Equal("New Tag", c.AlphaTag);
        Assert.Equal("New Desc", c.Description);
    }

    [Fact]
    public async Task SaveTransmission_ShouldPersistLog()
    {
        var log = new CallLog("test_id", DateTime.UtcNow.ToString("o"), 155.0, "Tag", "Desc", 45.0, -122.0, "audio.raw", 5.0, "Test transcription", 1234, 5678);
        await _db.SaveTransmissionAsync(log);

        var history = await _db.GetHistoryAsync(1);
        Assert.Single(history);
        var entry = history.First();
        Assert.Equal("Test transcription", entry.Transcription);
        Assert.Equal(1234, entry.SourceID);
        Assert.Equal(5678, entry.TargetID);
    }

    [Fact]
    public async Task ConcurrentReadsAndWrites_ShouldNotThrowDatabaseLocked()
    {
        // Regression guard for "SQLite Error 5: 'database is locked'": with WAL
        // journaling plus a busy_timeout, many concurrent writers and readers on
        // separate connections must all succeed rather than failing on lock
        // contention (as they did in the default rollback-journal mode).
        var now = DateTime.UtcNow.ToString("o");
        var tasks = new List<Task>();
        for (int i = 0; i < 50; i++)
        {
            var id = $"concurrent_{i}";
            tasks.Add(_db.SaveTransmissionAsync(
                new CallLog(id, now, 155.0, "PD", "d", null, null, null, 1.0, null, i, 4021)));
            tasks.Add(_db.AddAliasAsync(
                new RadioAlias { Kind = "SRC", Value = i, Name = $"Unit {i}", AlphaTag = "PD", Frequency = 155.0 }));
            tasks.Add(_db.GetHistoryAsync(100));
        }

        // Any lock contention would surface as a faulted task here.
        await Task.WhenAll(tasks);

        Assert.Equal(50, (await _db.GetHistoryAsync(1000)).Count());
        Assert.Equal(50, (await _db.GetAliasesAsync()).Count());
    }

    [Fact]
    public async Task AddAlias_ShouldPersist_AndUpsertOnConflict()
    {
        var id = await _db.AddAliasAsync(new RadioAlias { Kind = "SRC", Value = 101, Name = "Car 1", AlphaTag = "PD", Frequency = 155.0 });
        Assert.True(id > 0);

        var all = await _db.GetAliasesAsync();
        Assert.Single(all);
        Assert.Equal("Car 1", all.First().Name);

        // Same (kind, value, alphaTag, frequency) upserts the name rather than adding a row.
        await _db.AddAliasAsync(new RadioAlias { Kind = "SRC", Value = 101, Name = "Engine 1", AlphaTag = "PD", Frequency = 155.0 });
        all = await _db.GetAliasesAsync();
        Assert.Single(all);
        Assert.Equal("Engine 1", all.First().Name);
    }

    [Fact]
    public async Task UpdateAndDeleteAlias_ShouldWork()
    {
        var id = await _db.AddAliasAsync(new RadioAlias { Kind = "TG", Value = 4021, Name = "Dispatch", AlphaTag = "FD", Frequency = 154.4 });

        await _db.UpdateAliasAsync(new RadioAlias { Id = id, Kind = "TG", Value = 4021, Name = "Main Dispatch", AlphaTag = "FD", Frequency = 154.4 });
        Assert.Equal("Main Dispatch", (await _db.GetAliasesAsync()).First().Name);

        await _db.DeleteAliasAsync(id);
        Assert.Empty(await _db.GetAliasesAsync());
    }

    [Fact]
    public async Task ImportAliases_ShouldFillBlanks_WithoutOverwriting()
    {
        await _db.AddAliasAsync(new RadioAlias { Kind = "SRC", Value = 101, Name = "Original", AlphaTag = "PD", Frequency = 155.0 });

        var added = await _db.ImportAliasesAsync(new[]
        {
            new RadioAlias { Kind = "SRC", Value = 101, Name = "Should Not Win", AlphaTag = "PD", Frequency = 155.0 }, // conflict → skipped
            new RadioAlias { Kind = "TG", Value = 4021, Name = "Dispatch", AlphaTag = "PD", Frequency = 155.0 },        // new → added
        });

        Assert.Equal(1, added);
        var all = (await _db.GetAliasesAsync()).ToList();
        Assert.Equal(2, all.Count);
        Assert.Equal("Original", all.First(a => a.Kind == "SRC" && a.Value == 101).Name); // not overwritten
        Assert.Contains(all, a => a.Kind == "TG" && a.Value == 4021 && a.Name == "Dispatch");
    }

    [Fact]
    public async Task GetTransmissionHourlyCounts_ShouldBucketByUtcHour_WithinWindow()
    {
        CallLog At(string id, string timestamp) => new(id, timestamp, 155.0, "PD", "d", null, null, null, 1.0, null, null, null);
        await _db.SaveTransmissionAsync(At("h1", "2026-03-10T14:05:00.0000000Z"));
        await _db.SaveTransmissionAsync(At("h2", "2026-03-10T14:59:59.9990000Z"));
        await _db.SaveTransmissionAsync(At("h3", "2026-03-10T15:00:00.0000000Z"));
        await _db.SaveTransmissionAsync(At("h4", "2026-03-12T03:30:00.0000000Z"));
        // Before the window: must not be counted.
        await _db.SaveTransmissionAsync(At("h5", "2026-03-09T23:59:59.0000000Z"));

        var since = new DateTime(2026, 3, 10, 0, 0, 0, DateTimeKind.Utc);
        var buckets = (await _db.GetTransmissionHourlyCountsAsync(since)).ToList();

        Assert.Equal(
            new[] { ("2026-03-10T14:00:00Z", 2), ("2026-03-10T15:00:00Z", 1), ("2026-03-12T03:00:00Z", 1) },
            buckets.Select(b => (b.Hour, b.Count)));
    }

    [Fact]
    public async Task GetTransmissionStats_ShouldAggregateTheWindow()
    {
        const string inWindow = "2026-03-10T14:05:00.0000000Z";
        await _db.SaveTransmissionAsync(new CallLog("s1", inWindow, 155.0, "PD", "d", null, null, null, 10.0, "unit 4 responding", 101, 4021));
        await _db.SaveTransmissionAsync(new CallLog("s2", inWindow, 155.0, "PD", "d", null, null, null, 20.0, null, 101, 4021));
        await _db.SaveTransmissionAsync(new CallLog("s3", inWindow, 155.0, "PD", "d", null, null, null, 5.0, "", 202, 4021));
        await _db.SaveTransmissionAsync(new CallLog("s4", inWindow, 154.43, "Fire", "d", null, null, null, 30.0, "station 4", null, null) { DetectedTone = "Station 4" });
        // Before the window: must not appear anywhere.
        await _db.SaveTransmissionAsync(new CallLog("s5", "2026-03-01T00:00:00.0000000Z", 460.1, "Old", "d", null, null, null, 99.0, "old", 999, 999) { DetectedTone = "Old Tone" });

        // After the window: must not appear anywhere either.
        await _db.SaveTransmissionAsync(new CallLog("s6", "2026-03-20T00:00:00.0000000Z", 460.1, "Later", "d", null, null, null, 99.0, "later", 999, 999));

        var stats = await _db.GetTransmissionStatsAsync(
            new DateTime(2026, 3, 10, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 3, 11, 0, 0, 0, DateTimeKind.Utc), top: 10);

        Assert.Equal(4, stats.Summary.Transmissions);
        Assert.Equal(65.0, stats.Summary.AirtimeSeconds);
        Assert.Equal(30.0, stats.Summary.LongestSeconds);
        Assert.Equal(2, stats.Summary.Transcribed);   // an empty transcript does not count
        Assert.Equal(1, stats.Summary.ToneOuts);
        Assert.Equal(2, stats.Summary.ActiveChannels);
        Assert.Equal(1, stats.Summary.ActiveTalkgroups);
        Assert.Equal(2, stats.Summary.ActiveRadios);
        // Without detail the extra figures are left out.
        Assert.Null(stats.Previous);
        Assert.Empty(stats.Series);
        Assert.Empty(stats.Durations);

        Assert.Equal(new[] { ("PD", 3, 35.0), ("Fire", 1, 30.0) }, stats.Channels.Select(c => (c.AlphaTag, c.Count, c.AirtimeSeconds)));
        Assert.All(stats.Channels, c => Assert.Equal(inWindow, c.LastHeard));
        Assert.Equal(new[] { (4021L, 3) }, stats.Talkgroups.Select(t => (t.Id, t.Count)));
        Assert.Equal(new[] { (101L, 2), (202L, 1) }, stats.Sources.Select(s => (s.Id, s.Count)));
        Assert.Equal(new[] { ("Station 4", 1) }, stats.Tones.Select(t => (t.Name, t.Count)));
    }

    [Fact]
    public async Task GetTransmissionStats_OnAnEmptyWindow_ReturnsZeros()
    {
        var stats = await _db.GetTransmissionStatsAsync(DateTime.UtcNow.AddDays(-7), DateTime.UtcNow, top: 10, detail: true);

        Assert.Equal(0, stats.Summary.Transmissions);
        Assert.Equal(0, stats.Summary.AirtimeSeconds);
        Assert.Equal(0, stats.Summary.Incidents);
        Assert.Empty(stats.Channels);
        Assert.Empty(stats.Tones);
        Assert.Equal(0, stats.Previous!.Transmissions);
        Assert.Empty(stats.Series);
        Assert.Empty(stats.ChannelSeries);
        Assert.Empty(stats.Services);
        Assert.Empty(stats.CallTypes);
        // Every length bucket is there even with nothing in it.
        Assert.Equal(new[] { 0, 5, 15, 30, 60, 120 }, stats.Durations.Select(d => d.MinSeconds));
        Assert.All(stats.Durations, d => Assert.Equal(0, d.Count));
    }

    [Fact]
    public async Task GetTransmissionStats_WithDetail_FillsTheExtraFigures()
    {
        var since = new DateTime(2026, 3, 10, 0, 0, 0, DateTimeKind.Utc);
        var until = since.AddDays(1);
        string At(double hours) => since.AddHours(hours).ToString("o");
        await _db.SaveTransmissionAsync(new CallLog("a", At(14.1), 155.0, "PD", "d", null, null, null, 3.0, null, 101, 4021));
        await _db.SaveTransmissionAsync(new CallLog("b", At(14.5), 155.0, "PD", "d", null, null, null, 20.0, null, 101, 4021));
        await _db.SaveTransmissionAsync(new CallLog("c", At(15.2), 154.43, "Fire", "d", null, null, null, 150.0, null, null, null) { DetectedTone = "Station 4" });
        await _db.SaveTransmissionAsync(new CallLog("d", At(16.0), 155.0, "PD", "d", null, null, null, 4.0, null, 202, 4021) { DetectedTone = "EMRG" });
        // The day before: only in the previous window's figures.
        await _db.SaveTransmissionAsync(new CallLog("p", At(-2), 155.0, "PD", "d", null, null, null, 8.0, null, 101, 4021));
        // Two calls about one incident count once; a lone incident counts on its own.
        var first = Incident("a", "traffic_stop", "police");
        first.IncidentId = "a";
        var second = Incident("b", "traffic_stop", "police");
        second.IncidentId = "a";
        await _db.SaveInsightAsync(first);
        await _db.SaveInsightAsync(second);
        await _db.SaveInsightAsync(Incident("c", "fire", "fire"));

        var stats = await _db.GetTransmissionStatsAsync(since, until, top: 10, detail: true);

        // An emergency is not a tone-out, and not a tone set.
        Assert.Equal(1, stats.Summary.ToneOuts);
        Assert.Equal(1, stats.Summary.Emergencies);
        Assert.Equal(new[] { "Station 4" }, stats.Tones.Select(t => t.Name));
        Assert.Equal(2, stats.Summary.Incidents);

        Assert.Equal(1, stats.Previous!.Transmissions);
        Assert.Equal(8.0, stats.Previous.AirtimeSeconds);
        Assert.Equal(new[] { ("2026-03-09T22:00:00Z", 1) }, stats.PreviousSeries.Select(h => (h.Hour, h.Count)));

        Assert.Equal(
            new[] { ("2026-03-10T14:00:00Z", 2, 23.0), ("2026-03-10T15:00:00Z", 1, 150.0), ("2026-03-10T16:00:00Z", 1, 4.0) },
            stats.Series.Select(h => (h.Hour, h.Count, h.AirtimeSeconds)));
        Assert.Equal(
            new[] { ("PD", "2026-03-10T14:00:00Z", 2), ("Fire", "2026-03-10T15:00:00Z", 1), ("PD", "2026-03-10T16:00:00Z", 1) },
            stats.ChannelSeries.Select(h => (h.AlphaTag, h.Hour, h.Count)));

        Assert.Equal(new[] { (0, 2), (5, 0), (15, 1), (30, 0), (60, 0), (120, 1) }, stats.Durations.Select(d => (d.MinSeconds, d.Count)));
        Assert.Null(stats.Durations[^1].MaxSeconds);
        Assert.Equal(5, stats.Durations[0].MaxSeconds);

        Assert.Equal(new[] { ("police", 2), ("fire", 1) }, stats.Services.Select(s => (s.Name, s.Count)));
        Assert.Equal(new[] { ("fire", 1), ("traffic_stop", 1) }, stats.CallTypes.Select(s => (s.Name, s.Count)));
    }

    [Fact]
    public void ChannelSeries_RanksTheChannelsOnce()
    {
        // As a co-routine the ranking is re-run for every transmission in the window, and the
        // Statistics page times out.
        using var conn = _db.GetConnection();
        var plan = conn.Query("EXPLAIN QUERY PLAN\n" + SqlLoader.GetSql("Stats/ChannelSeries.sql"),
            new { Since = "2026", Until = "2027", ChannelLimit = 10 }).Select(r => (string)r.detail).ToList();

        Assert.Contains("MATERIALIZE top", plan);
    }

    [Fact]
    public async Task GetTransmissionStats_ShouldHonourTheTopLimit()
    {
        var now = DateTime.UtcNow.ToString("o");
        for (var i = 0; i < 5; i++)
            await _db.SaveTransmissionAsync(new CallLog($"t{i}", now, 150.0 + i, $"Ch{i}", "d", null, null, null, 1.0, null, null, null));

        var stats = await _db.GetTransmissionStatsAsync(DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddMinutes(1), top: 3);

        Assert.Equal(3, stats.Channels.Count);
        Assert.Equal(5, stats.Summary.ActiveChannels);
    }

    [Fact]
    public async Task GetAliasCandidates_ShouldGroupDistinctSrcAndTgPerChannel_WithinWindow()
    {
        var now = DateTime.UtcNow.ToString("o");
        // Same channel + SRC 101 twice (count 2), SRC 202 once, TG 4021.
        await _db.SaveTransmissionAsync(new CallLog("c1", now, 155.0, "PD", "d", null, null, null, 1.0, null, 101, 4021));
        await _db.SaveTransmissionAsync(new CallLog("c2", now, 155.0, "PD", "d", null, null, null, 1.0, null, 101, 4021));
        await _db.SaveTransmissionAsync(new CallLog("c3", now, 155.0, "PD", "d", null, null, null, 1.0, null, 202, null));
        // Stale (30 days ago) must be excluded from the 7-day window.
        var old = DateTime.UtcNow.AddDays(-30).ToString("o");
        await _db.SaveTransmissionAsync(new CallLog("c4", old, 155.0, "PD", "d", null, null, null, 1.0, null, 999, null));

        var cands = (await _db.GetAliasCandidatesAsync(7)).ToList();

        var src = cands.Where(c => c.Kind == "SRC").ToList();
        Assert.Contains(src, c => c.Value == 101 && c.Count == 2 && c.AlphaTag == "PD");
        Assert.Contains(src, c => c.Value == 202 && c.Count == 1);
        Assert.DoesNotContain(src, c => c.Value == 999);
        Assert.Contains(cands, c => c.Kind == "TG" && c.Value == 4021);
    }

    [Fact]
    public async Task GetTransmissionById_ShouldReturnMatchingLog()
    {
        var log = new CallLog("target_id", DateTime.UtcNow.ToString("o"), 155.0, "Tag", "Desc", 45.0, -122.0, "audio.raw", 5.0, "Linked transcription", 1234, 5678);
        await _db.SaveTransmissionAsync(log);

        var found = await _db.GetTransmissionByIdAsync("target_id");
        Assert.NotNull(found);
        Assert.Equal("target_id", found!.Id);
        Assert.Equal("Linked transcription", found.Transcription);

        var missing = await _db.GetTransmissionByIdAsync("does_not_exist");
        Assert.Null(missing);
    }

    [Fact]
    public async Task HierarchicalNavigation_ShouldReturnCorrectNodes()
    {
        var date1 = "2023-01-15T10:00:00";
        var date2 = "2023-01-15T11:00:00";
        var date3 = "2023-02-01T10:00:00";
        var date4 = "2024-01-01T10:00:00";

        await _db.SaveTransmissionAsync(new CallLog("1", date1, 155.0, "ChanA", "Desc1", null, null, null, 1));
        await _db.SaveTransmissionAsync(new CallLog("2", date2, 155.0, "ChanA", "Desc2", null, null, null, 1));
        await _db.SaveTransmissionAsync(new CallLog("3", date3, 156.0, "ChanB", "Desc3", null, null, null, 1));
        await _db.SaveTransmissionAsync(new CallLog("4", date4, 157.0, "ChanC", "Desc4", null, null, null, 1));

        // Test Years
        var years = (await _db.GetTransmissionYearsAsync()).ToList();
        Assert.Contains("2023", years);
        Assert.Contains("2024", years);
        Assert.Equal(2, years.Count);

        // Test Months for 2023
        var months23 = (await _db.GetTransmissionMonthsAsync("2023")).ToList();
        Assert.Contains("01", months23);
        Assert.Contains("02", months23);
        Assert.Equal(2, months23.Count);

        // Test Days for 2023-01
        var days23_01 = (await _db.GetTransmissionDaysAsync("2023", "01")).ToList();
        Assert.Single(days23_01);
        Assert.Equal("15", days23_01[0]);

        // Test Channels for 2023-01-15
        var channels = (await _db.GetTransmissionChannelsAsync("2023", "01", "15")).ToList();
        Assert.Single(channels);
        Assert.Equal("ChanA", channels[0].alphaTag);

        // Test Filtered Transmissions
        var logs = (await _db.GetTransmissionsAsync("2023", "01", "15", "ChanA", 155.0)).ToList();
        Assert.Equal(2, logs.Count);
    }

    /// <summary>The lookups by index must list exactly what grouping every call by SQLite's own local time does.</summary>
    [Fact]
    public async Task HierarchicalNavigation_MatchesGroupingEveryCallByLocalTime()
    {
        var random = new Random(1);
        var times = Enumerable.Range(0, 400).Select(_ => new DateTime(2021, 12, 1, 0, 0, 0, DateTimeKind.Utc).AddMinutes(random.Next(60 * 24 * 1500))).ToList();
        // Around local midnight, at the turn of a month and of a year.
        foreach (var midnight in new[] { new DateTime(2023, 1, 1), new DateTime(2023, 3, 1), new DateTime(2024, 3, 1) })
            times.AddRange(new[] { -1, 0, 1 }.Select(s => midnight.AddSeconds(s).ToUniversalTime()));
        for (int i = 0; i < times.Count; i++)
            await _db.SaveTransmissionAsync(new CallLog($"n{i}", times[i].ToString("o"), 155 + i % 3, $"Chan{i % 3}", "", null, null, null, 1));
        await _db.SaveTransmissionAsync(new CallLog("bad", "not a time", 155, "Bad", "", null, null, null, 1));

        using var conn = _db.GetConnection();
        List<string> Grouped(string format, string within) => conn.Query<string>(
            $"SELECT DISTINCT strftime('{format}', timestamp, 'localtime') AS p FROM transmissions WHERE strftime('%Y-%m-%d', timestamp, 'localtime') LIKE @within ORDER BY p DESC",
            new { within }).ToList();

        var years = (await _db.GetTransmissionYearsAsync()).ToList();
        Assert.Equal(Grouped("%Y", "%"), years);
        foreach (var year in years)
        {
            var months = (await _db.GetTransmissionMonthsAsync(year)).ToList();
            Assert.Equal(Grouped("%m", $"{year}-%"), months);
            foreach (var month in months)
            {
                var days = (await _db.GetTransmissionDaysAsync(year, month)).ToList();
                Assert.Equal(Grouped("%d", $"{year}-{month}-%"), days);
                foreach (var day in days)
                {
                    var channels = (await _db.GetTransmissionChannelsAsync(year, month, day)).Select(c => (string)c.alphaTag);
                    Assert.Equal(conn.Query<string>("SELECT DISTINCT alphaTag FROM transmissions WHERE strftime('%Y-%m-%d', timestamp, 'localtime') = @d ORDER BY 1",
                        new { d = $"{year}-{month}-{day}" }), channels);
                }
            }
        }
    }

    [Theory]
    [InlineData("x", "1", "1")]
    [InlineData("0", "1", "1")]
    [InlineData("9999", "12", "31")]
    [InlineData("2023", "13", "1")]
    [InlineData("2023", "2", "30")]
    public async Task HierarchicalNavigation_AnImpossibleDateHasNothing(string year, string month, string day)
    {
        await _db.SaveTransmissionAsync(new CallLog("1", "2023-01-15T10:00:00Z", 155, "A", "", null, null, null, 1));
        if (year is not "2023") Assert.Empty(await _db.GetTransmissionMonthsAsync(year));
        if (month is not "2") Assert.Empty(await _db.GetTransmissionDaysAsync(year, month));
        Assert.Empty(await _db.GetTransmissionChannelsAsync(year, month, day));
        Assert.Empty(await _db.GetTransmissionsAsync(year, month, day, "A", 155));
    }

    [Fact]
    public void ThereIsOneIndexOnTimestamp()
    {
        using var conn = _db.GetConnection();
        var indexes = conn.Query<string>("SELECT name FROM sqlite_master WHERE type = 'index' AND tbl_name = 'transmissions'").ToList();
        Assert.Contains("idx_transmissions_ts_id", indexes);
        Assert.DoesNotContain("idx_transmissions_timestamp", indexes);
        var plan = string.Join('\n', conn.Query(SqlLoader.GetSql("Aliases/Candidates.sql").Insert(0, "EXPLAIN QUERY PLAN\n"), new { Since = "2026" }).Select(r => (string)r.detail));
        Assert.Contains("SEARCH transmissions USING INDEX idx_transmissions_ts_id", plan);
    }

    [Fact]
    public async Task SearchTransmissions_ShouldFindMatches()
    {
        await _db.SaveTransmissionAsync(new CallLog("1", "2024-01-01", 155.0, "Police Dispatch", "Emergency call", null, null, null, 1, "Suspect fleeing north"));
        await _db.SaveTransmissionAsync(new CallLog("2", "2024-01-01", 156.0, "Fire Dispatch", "Building fire", null, null, null, 1, "Deploying ladder"));
        await _db.SaveTransmissionAsync(new CallLog("3", "2024-01-01", 157.0, "Taxi", "Ride request", null, null, null, 1, "Pickup at station"));

        // Search by AlphaTag
        var police = (await _db.SearchTransmissionsAsync("Police")).ToList();
        Assert.Single(police);
        Assert.Equal("1", police[0].Id);

        // Search by Description
        var fire = (await _db.SearchTransmissionsAsync("Building")).ToList();
        Assert.Single(fire);
        Assert.Equal("2", fire[0].Id);

        // Search by Transcription
        var suspect = (await _db.SearchTransmissionsAsync("fleeing")).ToList();
        Assert.Single(suspect);
        Assert.Equal("1", suspect[0].Id);

        // Search by Frequency string
        var freq = (await _db.SearchTransmissionsAsync("157")).ToList();
        Assert.Single(freq);
        Assert.Equal("3", freq[0].Id);
    }

    [Fact]
    public async Task DeleteTransmission_ShouldRemoveFromDatabase()
    {
        var log = new CallLog("delete_test_id", DateTime.UtcNow.ToString("o"), 155.0, "Tag", "Desc", null, null, null, 5.0);
        await _db.SaveTransmissionAsync(log);

        var before = await _db.GetHistoryAsync(100);
        Assert.Contains(before, l => l.Id == "delete_test_id");

        await _db.DeleteTransmissionAsync("delete_test_id");

        var after = await _db.GetHistoryAsync(100);
        Assert.DoesNotContain(after, l => l.Id == "delete_test_id");
    }

    [Fact]
    public async Task DeleteTransmission_WithUnknownId_ShouldNotThrow()
    {
        // Deleting a non-existent ID should complete without throwing an exception.
        // If an exception is thrown, this test will fail.
        await _db.DeleteTransmissionAsync("nonexistent_id");

        // Database should remain empty - the no-op delete did not affect any records.
        var history = await _db.GetHistoryAsync(100);
        Assert.Empty(history);
    }

    public void Dispose()
    {
        if (File.Exists(_testDbPath))
        {
            File.Delete(_testDbPath);
        }
    }

    private static CallLog Tx(string id, DateTime when, string? transcript = "Engine 2 respond") =>
        new(id, when.ToString("o"), 154.0, "FD Dispatch", "", null, null, $"{id}.raw", 3, transcript);

    private static TransmissionInsight Incident(string id, string callType, string service, double? lat = 42.78, double? lon = -71.23) => new()
    {
        TransmissionId = id, AnalyzedAt = DateTime.UtcNow.ToString("o"), IsIncident = true,
        CallType = callType, Service = service, Summary = "s", Address = "45 Main Street", Lat = lat, Lon = lon,
    };

    [Fact]
    public async Task Insight_RelatedCallId_RoundTrips()
    {
        await _db.SaveTransmissionAsync(Tx("a", DateTime.UtcNow));
        var insight = Incident("a", "alarm", "fire", null, null);
        insight.RelatedCallId = "earlier";
        insight.IncidentId = "earlier";
        await _db.SaveInsightAsync(insight);

        var got = await _db.GetInsightAsync("a");
        Assert.Equal("earlier", got!.RelatedCallId);
        Assert.Equal("earlier", got.IncidentId);
    }

    [Fact]
    public async Task GetChannelHistory_SameChannelTranscribedAndInsideTheWindow()
    {
        var now = new DateTime(2026, 11, 28, 14, 0, 0, DateTimeKind.Utc);
        await _db.SaveTransmissionAsync(Tx("in1", now.AddMinutes(-10)));
        await _db.SaveTransmissionAsync(Tx("in2", now.AddMinutes(-2)));
        await _db.SaveTransmissionAsync(Tx("old", now.AddMinutes(-20)));
        await _db.SaveTransmissionAsync(Tx("blank", now.AddMinutes(-3), "  "));
        await _db.SaveTransmissionAsync(Tx("none", now.AddMinutes(-4), null));
        await _db.SaveTransmissionAsync(Tx("self", now));
        await _db.SaveTransmissionAsync(Tx("later", now.AddMinutes(1)));
        await _db.SaveTransmissionAsync(new CallLog("otherTag", now.AddMinutes(-1).ToString("o"), 154.0, "PD Dispatch", "", null, null, "x.raw", 3, "Unit 5 responding"));
        await _db.SaveTransmissionAsync(new CallLog("otherFreq", now.AddMinutes(-1).ToString("o"), 154.01, "FD Dispatch", "", null, null, "x.raw", 3, "Unit 5 responding"));
        await _db.SaveInsightAsync(Incident("in1", "fire", "fire"));

        var rows = (await _db.GetChannelHistoryAsync("FD Dispatch", 154.0,
            now.AddMinutes(-15).ToString("o"), now.ToString("o"), "self", 10)).ToList();

        Assert.Equal(new[] { "in2", "in1" }, rows.Select(r => r.Id));
        Assert.Equal("fire", rows[1].CallType);
        Assert.Equal("s", rows[1].Summary);
        Assert.Equal("45 Main Street", rows[1].Address);
        Assert.Null(rows[0].CallType);

        var limited = await _db.GetChannelHistoryAsync("FD Dispatch", 154.0, now.AddMinutes(-15).ToString("o"), now.ToString("o"), "self", 1);
        Assert.Equal("in2", limited.Single().Id);
    }

    [Fact]
    public async Task GetChannelStreets_CountsMatchedAddressesOnThisChannelSince()
    {
        var now = new DateTime(2026, 11, 28, 14, 0, 0, DateTimeKind.Utc);
        async Task Matched(string id, DateTime when, string? address, double freq = 154.0, string tag = "FD Dispatch")
        {
            await _db.SaveTransmissionAsync(new CallLog(id, when.ToString("o"), freq, tag, "", null, null, $"{id}.raw", 3, "Engine 2 respond"));
            var insight = Incident(id, "fire", "fire");
            insight.MatchedAddress = address;
            await _db.SaveInsightAsync(insight);
        }
        await Matched("a", now.AddDays(-1), "16 SHEPARD AVE, SALEM, NH, 03079");
        await Matched("b", now.AddDays(-2), "16 SHEPARD AVE, SALEM, NH, 03079");
        await Matched("c", now.AddDays(-3), "1 LOWELL RD, SALEM, NH, 03079");
        await Matched("old", now.AddDays(-40), "1 LOWELL RD, SALEM, NH, 03079");
        await Matched("none", now.AddDays(-1), null);
        await Matched("pd", now.AddDays(-1), "9 MAIN ST, SALEM, NH, 03079", tag: "PD Dispatch");
        await Matched("freq", now.AddDays(-1), "9 MAIN ST, SALEM, NH, 03079", freq: 154.01);

        var rows = (await _db.GetChannelStreetsAsync("FD Dispatch", 154.0, now.AddDays(-30).ToString("o")))
            .OrderByDescending(r => r.Count).ToList();

        Assert.Equal(new[] { ("16 SHEPARD AVE, SALEM, NH, 03079", 2), ("1 LOWELL RD, SALEM, NH, 03079", 1) },
            rows.Select(r => (r.Address, r.Count)));
    }

    [Fact]
    public async Task GetIncidentCalls_NewestFirstWithTheirAnalysis()
    {
        var start = new DateTime(2026, 11, 28, 14, 0, 0, DateTimeKind.Utc);
        foreach (var (id, minute, incident) in new[] { ("c1", 0, "c1"), ("c2", 4, "c1"), ("c3", 6, "c1"), ("other", 5, "x") })
        {
            await _db.SaveTransmissionAsync(Tx(id, start.AddMinutes(minute)));
            var insight = Incident(id, "fire", "fire");
            insight.IncidentId = incident;
            insight.IncidentStatus = "on_scene";
            await _db.SaveInsightAsync(insight);
        }
        await _db.SaveTransmissionAsync(Tx("silent", start.AddMinutes(7), null));
        var silent = Incident("silent", "fire", "fire");
        silent.IncidentId = "c1";
        await _db.SaveInsightAsync(silent);

        var rows = (await _db.GetIncidentCallsAsync("c1", 20)).ToList();
        Assert.Equal(new[] { "c3", "c2", "c1" }, rows.Select(r => r.Id));
        Assert.Equal("Engine 2 respond", rows[0].Transcription);
        Assert.Equal("on_scene", rows[0].IncidentStatus);
        Assert.Equal("45 Main Street", rows[0].Address);
        Assert.Equal("FD Dispatch", rows[0].AlphaTag);

        // Over the limit, the first two calls stay and the middle goes.
        foreach (var n in Enumerable.Range(4, 5))
        {
            await _db.SaveTransmissionAsync(Tx($"c{n}", start.AddMinutes(10 + n)));
            var insight = Incident($"c{n}", "fire", "fire");
            insight.IncidentId = "c1";
            await _db.SaveInsightAsync(insight);
        }
        Assert.Equal(new[] { "c8", "c7", "c2", "c1" }, (await _db.GetIncidentCallsAsync("c1", 4)).Select(r => r.Id));
    }

    [Fact]
    public async Task IncidentSummary_SaveAndGet_RoundTrips()
    {
        var summary = new IncidentSummary
        {
            IncidentId = "c1", Headline = "Alarm at 16 Shepherd Ave", Summary = "Engine 1 on scene.", CallType = "alarm",
            Status = "on_scene", Units = new() { "Engine 1", "Ladder 2" },
            Timeline = new() { new IncidentTimelineEntry { CallId = "c1", Time = "2026-11-28T14:01:00Z", Unit = "Engine 1", Event = "Dispatched" } },
            Omitted = 1, CallCount = 2, UpdatedAt = "2026-11-28T14:06:00.0000000Z",
        };
        await _db.SaveIncidentSummaryAsync(summary);
        summary.Headline = "Alarm at 16 Shepherd Ave, cleared";
        await _db.SaveIncidentSummaryAsync(summary);     // upsert replaces

        var got = await _db.GetIncidentSummariesAsync(new[] { "c1", "missing", "c1" });

        var s = Assert.Single(got).Value;
        Assert.Equal("Alarm at 16 Shepherd Ave, cleared", s.Headline);
        Assert.Equal(new[] { "Engine 1", "Ladder 2" }, s.Units);
        var entry = Assert.Single(s.Timeline);
        Assert.Equal(("c1", "Engine 1", "Dispatched"), (entry.CallId, entry.Unit, entry.Event));
        Assert.Equal(1, s.Omitted);
        Assert.Equal(2, s.CallCount);
        Assert.Empty(await _db.GetIncidentSummariesAsync(Array.Empty<string>()));
    }

    [Fact]
    public async Task Insight_SaveAndGet_RoundTrips()
    {
        await _db.SaveTransmissionAsync(Tx("a", DateTime.UtcNow));
        await _db.SaveInsightAsync(Incident("a", "fire", "fire"));

        var got = await _db.GetInsightAsync("a");
        Assert.NotNull(got);
        Assert.True(got!.IsIncident);
        Assert.Equal("fire", got.CallType);
        Assert.Equal(42.78, got.Lat);

        // Upsert replaces.
        await _db.SaveInsightAsync(Incident("a", "medical", "fire"));
        Assert.Equal("medical", (await _db.GetInsightAsync("a"))!.CallType);
    }

    [Fact]
    public async Task GetMapCalls_FiltersByWindowTypeServiceAndLocation()
    {
        var now = DateTime.UtcNow;
        await _db.SaveTransmissionAsync(Tx("fire1", now.AddMinutes(-5)));
        await _db.SaveTransmissionAsync(Tx("med1", now.AddMinutes(-10)));
        await _db.SaveTransmissionAsync(Tx("theft1", now.AddMinutes(-15)));
        await _db.SaveTransmissionAsync(Tx("old", now.AddDays(-3)));
        await _db.SaveTransmissionAsync(Tx("nogeo", now.AddMinutes(-1)));
        await _db.SaveTransmissionAsync(Tx("routine", now.AddMinutes(-1)));
        await _db.SaveInsightAsync(Incident("fire1", "fire", "fire"));
        await _db.SaveInsightAsync(Incident("med1", "medical", "fire"));
        await _db.SaveInsightAsync(Incident("theft1", "theft", "police"));
        await _db.SaveInsightAsync(Incident("old", "fire", "fire"));
        await _db.SaveInsightAsync(Incident("nogeo", "fire", "fire", null, null));
        await _db.SaveInsightAsync(new TransmissionInsight { TransmissionId = "routine", AnalyzedAt = now.ToString("o") });

        var since = now.AddDays(-1).ToString("o");
        var all = (await _db.GetMapCallsAsync(new MapCallFilter(since, null, null, null, 100))).ToList();
        Assert.Equal(new[] { "fire1", "med1", "theft1" }, all.Select(c => c.Id));
        Assert.Equal("fire1.raw", all[0].AudioPath);

        var fireOnly = await _db.GetMapCallsAsync(new MapCallFilter(since, null, new[] { "fire", "theft" }, null, 100));
        Assert.Equal(new[] { "fire1", "theft1" }, fireOnly.Select(c => c.Id));

        var police = await _db.GetMapCallsAsync(new MapCallFilter(since, null, null, "police", 100));
        Assert.Equal(new[] { "theft1" }, police.Select(c => c.Id));

        var until = await _db.GetMapCallsAsync(new MapCallFilter(since, now.AddMinutes(-8).ToString("o"), null, null, 100));
        Assert.Equal(new[] { "med1", "theft1" }, until.Select(c => c.Id));
    }

    [Fact]
    public async Task GetMapCalls_CarryTheTone()
    {
        var now = DateTime.UtcNow;
        var toned = Tx("toned", now.AddMinutes(-2));
        toned.DetectedTone = "Station 1";
        await _db.SaveTransmissionAsync(toned);
        await _db.SaveTransmissionAsync(Tx("plain", now.AddMinutes(-1)));
        await _db.SaveInsightAsync(Incident("toned", "fire", "fire"));
        await _db.SaveInsightAsync(Incident("plain", "fire", "fire"));

        var calls = await _db.GetMapCallsAsync(new MapCallFilter(now.AddDays(-1).ToString("o"), null, null, null, 100, LocatedOnly: false));

        Assert.Equal(new[] { null, "Station 1" }, calls.Select(c => c.DetectedTone));
    }

    [Fact]
    public async Task GetMapCalls_ForTheReport_KeepsIncidentsWithoutALocation()
    {
        var now = DateTime.UtcNow;
        await _db.SaveTransmissionAsync(Tx("fire1", now.AddMinutes(-5)));
        await _db.SaveTransmissionAsync(Tx("nogeo", now.AddMinutes(-1)));
        await _db.SaveTransmissionAsync(Tx("routine", now.AddMinutes(-1)));
        await _db.SaveInsightAsync(Incident("fire1", "fire", "fire"));
        await _db.SaveInsightAsync(Incident("nogeo", "fire", "fire", null, null));
        await _db.SaveInsightAsync(new TransmissionInsight { TransmissionId = "routine", AnalyzedAt = now.ToString("o") });

        var calls = (await _db.GetMapCallsAsync(new MapCallFilter(now.AddDays(-1).ToString("o"), null, null, null, 100, LocatedOnly: false))).ToList();

        Assert.Equal(new[] { "nogeo", "fire1" }, calls.Select(c => c.Id));
        Assert.Null(calls[0].Lat);
        Assert.Null(calls[0].Lon);
        Assert.NotNull(calls[1].Lat);
    }

    [Fact]
    public async Task Channel_CityAndState_RoundTripAndLookUpByFrequency()
    {
        var id = await _db.AddChannelAsync(new Channel(154.43, "Salem FD", "Fire") { City = "Salem", State = "NH" });
        var got = await _db.GetChannelByFrequencyAsync(154.43);
        Assert.NotNull(got);
        Assert.Equal("Salem", got!.City);
        Assert.Equal("NH", got.State);

        got.City = "Windham";
        await _db.UpdateChannelAsync(got);
        Assert.Equal("Windham", (await _db.GetAllChannelsAsync()).Single(c => c.Id == id).City);

        Assert.Null(await _db.GetChannelByFrequencyAsync(460.1));
    }

    private static GroupingCall Grouping(TransmissionInsight i, DateTime when, string text = "respond", string tag = "FD Dispatch") =>
        new(i.TransmissionId, when.ToString("o"), tag, text, i.Service, i.CallType, i.Address, i.MatchedAddress, i.Lat, i.Lon);

    [Fact]
    public async Task IncidentGrouping_PoliceJoinTheFireCallForTheSameEvent()
    {
        var t0 = DateTime.UtcNow.AddHours(-2);
        await _db.SaveTransmissionAsync(Tx("fd", t0, "Rescue 4 respond, unconscious female, CPR in progress"));
        var fd = Incident("fd", "medical", "fire");
        fd.IncidentId = "fd";
        await _db.SaveInsightAsync(fd);

        var pd = Incident("pd", "other", "police");
        Assert.Equal("fd", await IncidentGrouping.ResolveAsync(_db, Grouping(pd, t0.AddMinutes(2), "Respond with fire for a cardiac arrest", "PD Dispatch")));
        Assert.Equal("pd", await IncidentGrouping.ResolveAsync(_db, Grouping(pd, t0.AddMinutes(2), "Serving paperwork at that address", "PD Dispatch")));
        Assert.Equal("pd", await IncidentGrouping.ResolveAsync(_db, Grouping(pd, t0.AddMinutes(20), "Respond with fire for a cardiac arrest", "PD Dispatch")));
    }

    [Fact]
    public async Task IncidentGrouping_SameAddressWithoutCoordinatesMatchesOnItsChannel()
    {
        var t0 = DateTime.UtcNow.AddHours(-2);
        await _db.SaveTransmissionAsync(Tx("a", t0));
        var a = Incident("a", "medical", "fire", null, null);
        a.IncidentId = "a";
        await _db.SaveInsightAsync(a);

        var b = Incident("b", "other", "fire", null, null);
        b.Address = "45 Main St";
        Assert.Equal("a", await IncidentGrouping.ResolveAsync(_db, Grouping(b, t0.AddMinutes(40))));
        Assert.Null(await IncidentGrouping.ResolveAsync(_db, Grouping(b, t0.AddMinutes(40), tag: "Other FD")));
        Assert.Null(await IncidentGrouping.ResolveAsync(_db, Grouping(b, t0.AddMinutes(70))));
        b.CallType = "traffic_collision";
        Assert.Null(await IncidentGrouping.ResolveAsync(_db, Grouping(b, t0.AddMinutes(40))));
        b.Address = "Main Street";
        Assert.Null(await IncidentGrouping.ResolveAsync(_db, Grouping(b, t0.AddMinutes(1))));
    }

    [Fact]
    public async Task IncidentGrouping_StreetCommandJoinsTheIncidentOnThatStreet()
    {
        var t0 = DateTime.UtcNow.AddHours(-2);
        await _db.SaveTransmissionAsync(Tx("henry", t0, "Rescue 1, Medic 1, you're responding 11 Henry Street, cardiac arrest"));
        var dispatch = Incident("henry", "medical", "fire");
        dispatch.Address = "11 Henry Street";
        dispatch.MatchedAddress = "11 HENRY ST, SALEM, NH, 03079";
        await _db.SaveInsightAsync(dispatch); // in no incident yet

        GroupingCall Command(string text, double minutes, string tag = "FD Dispatch", string? address = null) =>
            new("cmd", t0.AddMinutes(minutes).ToString("o"), tag, text, null, null, address, null, null, null);

        Assert.Null(await IncidentGrouping.CommandIncidentAsync(_db, Command("Henry Street Command", 24, tag: "Other FD")));
        Assert.Null(await IncidentGrouping.CommandIncidentAsync(_db, Command("Henry Street Command", 70)));
        Assert.Null(await IncidentGrouping.CommandIncidentAsync(_db, Command("Henry Street Command", -5)));
        Assert.Null(await IncidentGrouping.CommandIncidentAsync(_db,
            Command("On scene, 40 Henry Street. I'll have Henry Street Command", 24, address: "40 Henry Street")));
        Assert.Null((await _db.GetInsightAsync("henry"))!.IncidentId);

        Assert.Equal("henry", await IncidentGrouping.CommandIncidentAsync(_db, Command("Fire alarm to Henry Street Command, 20-minute mark", 24)));
        Assert.Equal("henry", (await _db.GetInsightAsync("henry"))!.IncidentId);
    }

    [Fact]
    public async Task UngroupedIncidents_IncludeCallsLinkedToAnIncidentCall()
    {
        var t0 = DateTime.UtcNow.AddHours(-1);
        foreach (var (id, related, incident) in new[] { ("a", null, true), ("b", "a", true), ("chatter", null, false), ("c", "chatter", true) })
        {
            await _db.SaveTransmissionAsync(Tx(id, t0));
            var insight = Incident(id, "fire", "fire", null, null);
            insight.IsIncident = incident;
            insight.RelatedCallId = related;
            await _db.SaveInsightAsync(insight);
        }
        var pending = Assert.Single(await _db.GetUngroupedIncidentsAsync());
        Assert.Equal(("b", "a"), (pending.TransmissionId, pending.RelatedCallId));
    }

    [Fact]
    public async Task IncidentGrouping_SameServiceNearbyAndRecentShareAnIncident()
    {
        var t0 = DateTime.UtcNow.AddHours(-2);
        async Task<string?> Analyze(string id, DateTime when, string service, double lat = 42.78, double lon = -71.23, string type = "fire")
        {
            await _db.SaveTransmissionAsync(Tx(id, when));
            var insight = Incident(id, type, service, lat, lon);
            insight.IncidentId = await IncidentGrouping.ResolveAsync(_db, Grouping(insight, when));
            await _db.SaveInsightAsync(insight);
            return insight.IncidentId;
        }

        Assert.Equal("dispatch", await Analyze("dispatch", t0, "fire"));
        // 50 m away, 5 min later: same incident.
        Assert.Equal("dispatch", await Analyze("onscene", t0.AddMinutes(5), "fire", 42.78045));
        // Chains: 18 min after dispatch but 13 min after "onscene".
        Assert.Equal("dispatch", await Analyze("cleared", t0.AddMinutes(18), "fire"));
        // Police making a traffic stop at the same address stay separate.
        Assert.Equal("stop", await Analyze("stop", t0.AddMinutes(1), "police", type: "traffic_stop"));
        // Same service and street address but another town (~1 km): coordinates decide.
        Assert.Equal("elsewhere", await Analyze("elsewhere", t0.AddMinutes(2), "fire", 42.79));
        // Same spot, an hour later: a new incident.
        Assert.Equal("later", await Analyze("later", t0.AddMinutes(80), "fire"));

        var calls = (await _db.GetMapCallsAsync(new MapCallFilter(t0.AddMinutes(-1).ToString("o"), null, null, null, 100))).ToList();
        Assert.Equal("dispatch", calls.Single(c => c.Id == "cleared").IncidentId);
    }

    [Fact]
    public async Task IncidentGrouping_BackfillOrderNewestFirstStillGroups()
    {
        var t0 = DateTime.UtcNow.AddHours(-2);
        await _db.SaveTransmissionAsync(Tx("first", t0));
        await _db.SaveTransmissionAsync(Tx("second", t0.AddMinutes(4)));

        var second = Incident("second", "fire", "fire");
        second.IncidentId = await IncidentGrouping.ResolveAsync(_db, Grouping(second, t0.AddMinutes(4)));
        await _db.SaveInsightAsync(second);
        var first = Incident("first", "fire", "fire");
        first.IncidentId = await IncidentGrouping.ResolveAsync(_db, Grouping(first, t0));

        Assert.Equal("second", first.IncidentId);
    }

    [Fact]
    public async Task UngroupedIncidents_AreListedOldestFirstUntilAssigned()
    {
        var t0 = DateTime.UtcNow.AddHours(-1);
        await _db.SaveTransmissionAsync(Tx("b", t0.AddMinutes(2)));
        await _db.SaveTransmissionAsync(Tx("a", t0));
        await _db.SaveTransmissionAsync(Tx("nogeo", t0));
        await _db.SaveInsightAsync(Incident("b", "fire", "fire"));
        await _db.SaveInsightAsync(Incident("a", "fire", "fire"));
        await _db.SaveInsightAsync(Incident("nogeo", "fire", "fire", null, null));

        var pending = (await _db.GetUngroupedIncidentsAsync()).ToList();
        Assert.Equal(new[] { "a", "b" }, pending.Select(p => p.TransmissionId));
        Assert.Equal("fire", pending[0].Service);

        // Before grouping, a map call is its own incident.
        var since = t0.AddMinutes(-1).ToString("o");
        Assert.Equal("a", (await _db.GetMapCallsAsync(new MapCallFilter(since, null, null, null, 100))).Single(c => c.Id == "a").IncidentId);

        await _db.SetIncidentIdAsync("a", "a");
        await _db.SetIncidentIdAsync("b", "a");
        Assert.Empty(await _db.GetUngroupedIncidentsAsync());
        Assert.Equal("a", (await _db.GetInsightAsync("b"))!.IncidentId);
    }

    [Fact]
    public async Task GetUnanalyzed_SkipsAnalyzedAndUntranscribed()
    {
        var now = DateTime.UtcNow;
        await _db.SaveTransmissionAsync(Tx("done", now));
        await _db.SaveTransmissionAsync(Tx("todo", now.AddMinutes(-1)));
        await _db.SaveTransmissionAsync(Tx("blank", now.AddMinutes(-2), null));
        await _db.SaveInsightAsync(new TransmissionInsight { TransmissionId = "done", AnalyzedAt = now.ToString("o") });

        var pending = (await _db.GetUnanalyzedAsync(10)).ToList();
        Assert.Equal(new[] { "todo" }, pending.Select(l => l.Id));
        Assert.Equal("Engine 2 respond", pending[0].Transcription);
        Assert.Equal(1, await _db.CountUnanalyzedAsync());
    }

    [Fact]
    public async Task GetUnanalyzed_SinceLimitsItToRecentCalls()
    {
        var now = DateTime.UtcNow;
        await _db.SaveTransmissionAsync(Tx("today", now.AddHours(-3)));
        await _db.SaveTransmissionAsync(Tx("yesterday", now.AddHours(-30)));
        await _db.SaveTransmissionAsync(Tx("lastWeek", now.AddDays(-6)));
        var since = now.AddDays(-2).ToString("o");

        Assert.Equal(new[] { "today", "yesterday" }, (await _db.GetUnanalyzedAsync(10, since)).Select(l => l.Id));
        Assert.Equal(2, await _db.CountUnanalyzedAsync(since));
        Assert.Equal(3, await _db.CountUnanalyzedAsync());
    }

    [Fact]
    public async Task History_CarriesIncidentInsights_ButNotRoutineOnes()
    {
        var now = DateTime.UtcNow;
        await _db.SaveTransmissionAsync(Tx("inc", now.AddMinutes(-2)));
        await _db.SaveTransmissionAsync(Tx("chatter", now.AddMinutes(-1)));
        await _db.SaveTransmissionAsync(Tx("plain", now));
        await _db.SaveInsightAsync(Incident("inc", "fire", "fire"));
        await _db.SaveInsightAsync(new TransmissionInsight { TransmissionId = "chatter", AnalyzedAt = now.ToString("o") });

        var history = (await _db.GetHistoryAsync()).ToDictionary(l => l.Id);

        Assert.Equal("fire", history["inc"].Insight?.CallType);
        Assert.True(history["inc"].Insight!.IsIncident);
        Assert.Null(history["chatter"].Insight);
        Assert.Null(history["plain"].Insight);
        Assert.Equal("fire", (await _db.GetTransmissionByIdAsync("inc"))!.Insight?.CallType);
        Assert.Equal("fire", (await _db.SearchTransmissionsAsync("Engine")).FirstOrDefault(l => l.Id == "inc")?.Insight?.CallType);
    }

    [Fact]
    public async Task DeleteTransmission_RemovesItsInsight()
    {
        await _db.SaveTransmissionAsync(Tx("gone", DateTime.UtcNow));
        await _db.SaveInsightAsync(Incident("gone", "fire", "fire"));

        await _db.DeleteTransmissionAsync("gone");

        Assert.Null(await _db.GetInsightAsync("gone"));
    }

    [Fact]
    public async Task QueryTransmissions_PagesWithoutGapsOrDuplicates()
    {
        var t0 = new DateTime(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc);
        for (var i = 0; i < 25; i++)
        {
            await _db.SaveTransmissionAsync(Tx($"log_{i:D2}", t0.AddMinutes(i)));
        }
        // Two rows sharing a timestamp must still be split cleanly across pages.
        await _db.SaveTransmissionAsync(Tx("log_tie", t0.AddMinutes(14)));

        var seen = new List<string>();
        var pageSizes = new List<int>();
        TransmissionCursor? cursor = null;
        do
        {
            var page = await _db.QueryTransmissionsAsync(new TransmissionQuery { Limit = 10, Cursor = cursor });
            pageSizes.Add(page.Items.Count);
            seen.AddRange(page.Items.Select(l => l.Id));
            cursor = page.NextCursor is null ? null : Decode(page.NextCursor);
        } while (cursor != null);

        Assert.Equal(new[] { 10, 10, 6 }, pageSizes);
        Assert.Equal(26, seen.Distinct().Count());
        Assert.Equal("log_24", seen[0]);
        Assert.Equal("log_00", seen[^1]);
        // Newest first, ties broken by id descending.
        Assert.True(seen.IndexOf("log_tie") < seen.IndexOf("log_14"));
    }

    [Fact]
    public async Task QueryTransmissions_ExactPageHasNoNextCursor()
    {
        var now = DateTime.UtcNow;
        for (var i = 0; i < 5; i++) await _db.SaveTransmissionAsync(Tx($"x{i}", now.AddSeconds(i)));

        var page = await _db.QueryTransmissionsAsync(new TransmissionQuery { Limit = 5 });

        Assert.Equal(5, page.Items.Count);
        Assert.Null(page.NextCursor);
    }

    [Fact]
    public async Task QueryTransmissions_AppliesEachFilter()
    {
        var t0 = new DateTime(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc);
        await _db.SaveTransmissionAsync(new CallLog("a", t0.ToString("o"), 154.43, "FD Dispatch", "", null, null, "a.raw", 3, "Engine 2 respond to Main", 101, 4021));
        await _db.SaveTransmissionAsync(new CallLog("b", t0.AddHours(1).ToString("o"), 155.61, "PD Dispatch", "", null, null, "b.raw", 3, "Traffic stop on Elm") { DetectedTone = "Station 1" });
        await _db.SaveTransmissionAsync(new CallLog("c", t0.AddHours(2).ToString("o"), 154.43, "FD Dispatch", "", null, null, "c.raw", 3, "Box alarm"));
        await _db.SaveTransmissionAsync(new CallLog("d", t0.AddHours(3).ToString("o"), 155.61, "PD Dispatch", "", null, null, "d.raw", 3, "Clear") { DetectedTone = "EMRG" });
        await _db.SetFavoriteAsync("c", true);
        await _db.AddRadioEventAsync(new RadioEvent { Id = "ev1", Timestamp = t0.AddHours(2).ToString("o"), Type = "TONE_OUT", Label = "Station 2", TransmissionId = "c" });
        await _db.AddRadioEventAsync(new RadioEvent { Id = "ev2", Timestamp = t0.AddHours(3).ToString("o"), Type = "MDC_PTT", Label = "Unit 5", TransmissionId = "d" });
        await _db.SaveInsightAsync(Incident("a", "fire", "fire"));

        async Task<string[]> Ids(TransmissionQuery q) =>
            (await _db.QueryTransmissionsAsync(q)).Items.Select(l => l.Id).ToArray();

        Assert.Equal(new[] { "c", "a" }, await Ids(new() { Channel = "FD Dispatch" }));
        Assert.Equal(new[] { "d", "b" }, await Ids(new() { Frequency = 155.6100001 }));
        Assert.Equal(new[] { "c", "b" }, await Ids(new() { SinceUtc = t0.AddHours(1).ToString("o"), UntilUtc = t0.AddHours(3).ToString("o") }));
        Assert.Equal(new[] { "b" }, await Ids(new() { Search = "elm" }));
        Assert.Equal(new[] { "c" }, await Ids(new() { FavoritesOnly = true }));
        // Tone-outs: a detected tone, or referenced by a TONE_OUT event (not other event types).
        Assert.Equal(new[] { "c", "b" }, await Ids(new() { TonesOnly = true }));
        Assert.Equal(new[] { "a" }, await Ids(new() { IncidentsOnly = true }));
        // Emergencies are their own filter and are not tone-outs.
        Assert.Equal(new[] { "d" }, await Ids(new() { EmergenciesOnly = true }));
        Assert.Equal(new[] { "c" }, await Ids(new() { Channel = "FD Dispatch", FavoritesOnly = true }));
        Assert.Equal(new[] { "a" }, await Ids(new() { Talkgroup = 4021 }));
        Assert.Equal(new[] { "a" }, await Ids(new() { Source = 101 }));
        Assert.Empty(await Ids(new() { Source = 4021 }));

        var batch = await _db.QueryTransmissionsAsync(new TransmissionQuery { Ids = new[] { "a", "d", "missing" }, Limit = 1 });
        Assert.Equal(new[] { "d", "a" }, batch.Items.Select(l => l.Id));
        Assert.Null(batch.NextCursor);
        Assert.Equal("fire", batch.Items.Single(l => l.Id == "a").Insight?.CallType);
    }

    [Fact]
    public async Task GetTransmissions_ByLocalDay_IncludesTheWholeLocalDayOnly()
    {
        var dayStart = new DateTime(2026, 3, 10, 0, 0, 0, DateTimeKind.Local);
        await _db.SaveTransmissionAsync(new CallLog("before", dayStart.AddMinutes(-1).ToUniversalTime().ToString("o"), 155.0, "ChanA", "", null, null, null, 1));
        await _db.SaveTransmissionAsync(new CallLog("first", dayStart.ToUniversalTime().ToString("o"), 155.0, "ChanA", "", null, null, null, 1));
        await _db.SaveTransmissionAsync(new CallLog("last", dayStart.AddDays(1).AddMinutes(-1).ToUniversalTime().ToString("o"), 155.0, "ChanA", "", null, null, null, 1));
        await _db.SaveTransmissionAsync(new CallLog("after", dayStart.AddDays(1).ToUniversalTime().ToString("o"), 155.0, "ChanA", "", null, null, null, 1));

        var logs = (await _db.GetTransmissionsAsync("2026", "03", "10", "ChanA", 155.0)).Select(l => l.Id).ToArray();

        Assert.Equal(new[] { "last", "first" }, logs);
        Assert.Empty(await _db.GetTransmissionsAsync("2026", "02", "30", "ChanA", 155.0));
    }

    [Fact]
    public async Task SaveTransmission_WithoutTimestamp_UsesRoundTripFormat()
    {
        var log = new CallLog("no_ts", "", 155.0, "Tag", "", null, null, null, 1);

        await _db.SaveTransmissionAsync(log);

        var saved = await _db.GetTransmissionByIdAsync("no_ts");
        Assert.EndsWith("Z", saved!.Timestamp);
        Assert.Contains("T", saved.Timestamp);
    }

    private static TransmissionCursor Decode(string cursor)
    {
        Assert.True(TransmissionCursor.TryDecode(cursor, out var c));
        return c;
    }

    [Fact]
    public async Task AiFeaturesEnabled_DefaultsToFalse()
    {
        Assert.Equal("false", await _db.GetSettingAsync("AiFeaturesEnabled"));
    }
}
