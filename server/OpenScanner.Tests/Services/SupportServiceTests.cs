using System.IO.Compression;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using OpenScanner.Server;
using OpenScanner.Server.Models;
using OpenScanner.Server.Services;
using OpenScanner.Server.Interfaces;
using Xunit;

namespace OpenScanner.Tests;

public class SupportServiceTests
{
    private readonly Mock<IConfiguration> _configMock = new();
    private readonly Mock<ILoggerProvider> _loggerProviderMock = new();
    private readonly Mock<IDatabase> _dbMock = new();
    private readonly Mock<IRadioSource> _radioMock = new();
    private readonly Mock<ITranscriptionService> _transcriptionMock = new();
    private readonly Mock<IRecordingService> _recordingMock = new();
    private readonly Mock<GpsService> _gpsMock;
    private readonly WebSocketBroadcaster _broadcaster;
    private readonly RecordingCleanupService _cleanup;

    public SupportServiceTests()
    {
        _gpsMock = new Mock<GpsService>(new Mock<ILogger<GpsService>>().Object);
        _broadcaster = new WebSocketBroadcaster(_radioMock.Object, new Mock<ILogger<WebSocketBroadcaster>>().Object);
        _cleanup = new RecordingCleanupService(_dbMock.Object, new Mock<ILogger<RecordingCleanupService>>().Object, new ConfigurationBuilder().Build());
        _recordingMock.Setup(r => r.ActiveRecordingIds).Returns(new List<string>());

        // Setup Logger Provider
        var memLogger = new MemoryLoggerProvider();
        _loggerProviderMock.As<ILoggerProvider>(); // Just a placeholder, we'll pass concrete memLogger
    }

    [Fact]
    public async Task SupportPackage_HasNoPrivateDetails()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"openscanner_support_{Guid.NewGuid():N}.db");
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = $"Data Source={dbPath};Pooling=False",
            ["SOME_ENV_VAR"] = "private-env",
            ["Transcription:Prompt"] = "private-prompt",
            ["Transcription:Model"] = "medium.en",
        }).Build();
        try
        {
            var db = new Database(config, new Mock<ILogger<Database>>().Object);
            var channel = new Channel
            {
                Frequency = 151.2, AlphaTag = "private-channel", Mode = "P25", City = "private-city", Lat = 41.98765, Lon = -71.98765,
                SdrDeviceId = "sn:private-serial", EncryptionKeys = [new ChannelKey { Type = "des", KeyId = 1, Secret = "A1B2C3D4E5F60718" }],
            };
            await db.AddChannelAsync(channel);
            await db.SaveTransmissionAsync(new CallLog("t1", DateTime.UtcNow.ToString("o"), 151.2, "Tag", "Desc", 41.98765, -71.98765, "a.mp3", 5.0, "private-transcript", 1, 2));
            await db.SetSettingAsync("NtfyToken", "tk_private");
            await db.SetSettingAsync("RemoteTranscriptionUrl", "http://private-host.lan:9000");
            await db.SetSettingAsync("ExtraAiServerUrls", """["http://stormbox.lan:9000"]""");

            var logs = new MemoryLoggerProvider();
            logs.CreateLogger("Test").LogWarning("Failed with tk_private at private-host.lan:9000 and stormbox.lan:9000 (192.168.7.20) on sn:private-serial");
            _radioMock.Setup(r => r.GetState()).Returns(new ScannerState("RECEIVING", 0, CurrentChannel: channel,
                Gps: new GpsData(41.98765, -71.98765, 0, 0, "", 3, 8), LastTranscription: "private-transcript", DeviceName: "private-label",
                Devices: [new SdrDeviceState("sn:private-serial", "private-label", "RTL2838UHIDIR", "private-serial", true, true, "Hop", "SCANNING", true, "Digital", 20, null, 151.2, [151.2])]));
            _transcriptionMock.Setup(t => t.GetQueueStatus()).Returns(new TranscriptionQueueStatus(7, 1));
            var update = new UpdateStatus { State = "failed", Error = "Could not reach 192.168.7.20", Log = ["Downloading http://private-host.lan/x"] };
            var service = new SupportService(config, logs, db, _radioMock.Object, _gpsMock.Object, _transcriptionMock.Object, _broadcaster, _recordingMock.Object, _cleanup);

            using var archive = new ZipArchive(new MemoryStream(await service.CreateSupportPackageAsync(update)), ZipArchiveMode.Read);
            Assert.Equal(new[] { "application.log", "config_summary.json", "database_summary.json", "radio.json", "service_problems.log", "system_info.json", "transcription.json", "update.json" },
                archive.Entries.Select(e => e.Name).Order());
            var text = new Dictionary<string, string>();
            foreach (var entry in archive.Entries)
            {
                using var reader = new StreamReader(entry.Open());
                text[entry.Name] = await reader.ReadToEndAsync();
            }

            foreach (var secret in new[] { "private", "stormbox", "A1B2C3D4E5F60718", "98765", "192.168." })
                Assert.All(text, f => Assert.DoesNotContain(secret, f.Value));

            Assert.Contains("medium.en", text["config_summary.json"]);
            Assert.Contains("RTL2838UHIDIR", text["radio.json"]);
            Assert.Contains("\"PinnedToSdr\": 1", text["radio.json"]);
            Assert.Contains("\"Queued\": 7", text["transcription.json"]);
            Assert.Contains("failed", text["update.json"]);
            using var summary = System.Text.Json.JsonDocument.Parse(text["database_summary.json"]);
            var contents = summary.RootElement.GetProperty("Contents");
            Assert.Equal("ok", contents.GetProperty("QuickCheck").GetString());
            Assert.Equal(1, contents.GetProperty("TableRows").GetProperty("transmissions").GetInt64());
            Assert.True(contents.GetProperty("ChannelsByMode").GetProperty("P25").GetInt64() >= 1);
        }
        finally
        {
            foreach (var f in new[] { dbPath, dbPath + "-wal", dbPath + "-shm" }) File.Delete(f);
        }
    }

    [Fact]
    public void Journal_KeepsOnlyProblems()
    {
        static string Line(string message, string source = "OpenScanner.Server") => System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["__REALTIME_TIMESTAMP"] = "1765152000000000", ["SYSLOG_IDENTIFIER"] = source, ["MESSAGE"] = message,
        });
        var json = string.Join('\n',
            Line("info: OpenScanner.Server.Services.RecordingService[0]"),
            Line("      Transcription completed for log 1: private"),
            Line("warn: OpenScanner.Server.Devices.RtlDevice[0]"),
            Line("      SDR delivered no data"),
            Line("fail: OpenScanner.Server.Services.WhisperTranscriptionService[0]"),
            Line("      Whisper failed with exit code 1."),
            Line("      Stdout: private"),
            Line("      private too"),
            Line("private output from another program"),
            Line("      private"),
            "not json",
            "{\"MESSAGE\":[1,2]}",
            Line("Unhandled exception. System.InvalidOperationException: boom"),
            Line("   at Some.Method()"),
            Line("openscanner.service: Main process exited, code=dumped, status=6/ABRT", "systemd"));

        var problems = SupportJournal.ExtractProblems(json, 10);

        Assert.Equal(4, problems.Count);
        Assert.All(problems, p => Assert.DoesNotContain("private", p));
        Assert.EndsWith("SDR delivered no data", problems[0]);
        Assert.Contains("exit code 1", problems[1]);
        Assert.EndsWith("boom\n   at Some.Method()", problems[2]);
        Assert.EndsWith("status=6/ABRT", problems[3]);
        Assert.Equal(problems[3], Assert.Single(SupportJournal.ExtractProblems(json, 1)));
        Assert.Empty(SupportJournal.ExtractProblems(null, 10));
    }

    [Fact]
    public void ParseThrottled_ReadsTheFlags()
    {
        var flags = SupportService.ParseThrottled("throttled=0x50000\n")!;
        Assert.False(flags["LowVoltageNow"]);
        Assert.True(flags["LowVoltageSinceBoot"]);
        Assert.True(flags["ThrottledSinceBoot"]);
        Assert.Null(SupportService.ParseThrottled("error"));
        Assert.Null(SupportService.ParseThrottled(null));
    }

    [Theory]
    [InlineData("Connection refused (10.0.0.5:9000)", "Connection refused ([ip]:9000)")]
    [InlineData("from fe80::1ff:fe23:4567:890a now", "from [ip] now")]
    [InlineData("Sending HTTP request POST https://ntfy.sh/abc?x=1", "Sending HTTP request POST [url]")]
    [InlineData("analysis failed (HTTP 422): {\"input\":\"12 Main St\"}\nmore", "analysis failed (HTTP 422): [removed]")]
    [InlineData("Starting SDR sn:00000001 (Hop, 3 channels)", "Starting SDR sn:[serial] (Hop, 3 channels)")]
    [InlineData("0:  Realtek, RTL2838UHIDIR, SN: 00000001", "0:  Realtek, RTL2838UHIDIR, SN: [serial]")]
    [InlineData("topic fire, firehouse", "topic [removed], firehouse")]
    [InlineData("Saved to /home/someone/data/a.mp3", "Saved to ~/data/a.mp3")]
    [InlineData("2026-12-07 12:30:05 [Information] Locked on 154.4300 MHz, version 1.2.3", "2026-12-07 12:30:05 [Information] Locked on 154.4300 MHz, version 1.2.3")]
    public void LogScrubber_RemovesOnlyPrivateDetails(string entry, string expected)
    {
        Assert.Equal(expected, new SupportLogScrubber(new[] { "fire", null, "" }, "/home/someone").Scrub(entry));
    }

    [Fact]
    public void GetVersionInfo_ReturnsDictionary()
    {
        // Arrange
        var memLogger = new MemoryLoggerProvider();
        var service = new SupportService(_configMock.Object, memLogger, _dbMock.Object, _radioMock.Object, _gpsMock.Object, _transcriptionMock.Object, _broadcaster, _recordingMock.Object, _cleanup);

        // Act
        var info = service.GetVersionInfo();

        // Assert
        Assert.NotNull(info);
        // It should at least contain Commit (either hash or Unknown)
        Assert.True(info.ContainsKey("Commit"));
    }

    [Fact]
    public async Task CreateSupportPackage_ContainsExpectedFiles()
    {
        // Arrange
        var memLogger = new MemoryLoggerProvider();
        var logger = memLogger.CreateLogger("Test");
        logger.LogInformation("Test Log Entry");

        var configSection = new Mock<IConfigurationSection>();
        configSection.Setup(x => x.Value).Returns("SecretValue");
        configSection.Setup(x => x.Key).Returns("MySecretKey");
        // Mocking IConfiguration is tedious, skipping strict config check for now

        _radioMock.Setup(r => r.GetState()).Returns(new ScannerState("IDLE", 0));
        _gpsMock.Object.OnGpsUpdate += (d) => { }; // trigger init

        var service = new SupportService(_configMock.Object, memLogger, _dbMock.Object, _radioMock.Object, _gpsMock.Object, _transcriptionMock.Object, _broadcaster, _recordingMock.Object, _cleanup);

        // Act
        var zipBytes = await service.CreateSupportPackageAsync();

        // Assert
        Assert.NotNull(zipBytes);
        Assert.True(zipBytes.Length > 0);

        using var ms = new MemoryStream(zipBytes);
        using var archive = new ZipArchive(ms, ZipArchiveMode.Read);

        Assert.Contains(archive.Entries, e => e.Name == "application.log");
        Assert.Contains(archive.Entries, e => e.Name == "system_info.json");
        Assert.Contains(archive.Entries, e => e.Name == "config_summary.json");
        
        // Verify log content
        var logEntry = archive.GetEntry("application.log");
        using var reader = new StreamReader(logEntry!.Open());
        var logContent = await reader.ReadToEndAsync();
        Assert.Contains("Test Log Entry", logContent);

        // Verify system info content
        var sysEntry = archive.GetEntry("system_info.json");
        using var sysReader = new StreamReader(sysEntry!.Open());
        var sysContent = await sysReader.ReadToEndAsync();
        Assert.Contains("Uptime", sysContent);
        Assert.Contains("CpuLoad", sysContent);
        Assert.Contains("MemoryUsage", sysContent);
        Assert.Contains("Scanner", sysContent);
    }

    [Fact]
    public void GetSystemStats_ReturnsStats_WithPlausibleTemperature()
    {
        // Arrange
        var memLogger = new MemoryLoggerProvider();
        _transcriptionMock.Setup(t => t.GetQueueStatus()).Returns(new TranscriptionQueueStatus(0, 0));
        var service = new SupportService(_configMock.Object, memLogger, _dbMock.Object, _radioMock.Object, _gpsMock.Object, _transcriptionMock.Object, _broadcaster, _recordingMock.Object, _cleanup);

        // Act
        var stats = service.GetSystemStats();

        // Assert
        Assert.NotNull(stats);
        // TempCelsius is null when no thermal sensor is available (e.g. macOS/CI without /sys/class/thermal);
        // when present it must be a plausible reading.
        if (stats.TempCelsius.HasValue)
            Assert.InRange(stats.TempCelsius.Value, 0.1, 200.0);
    }
}
