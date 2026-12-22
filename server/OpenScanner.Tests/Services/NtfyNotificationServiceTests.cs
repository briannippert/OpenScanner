using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;
using OpenScanner.Server.Services;
using Xunit;

namespace OpenScanner.Tests.Services;

public class NtfyNotificationServiceTests
{
    private readonly Mock<IRadioSource> _radio = new();
    private readonly Mock<ITranscriptionService> _transcription = new();
    private readonly Dictionary<string, string> _settings = new()
    {
        ["NtfyEnabled"] = "true",
        ["NtfyTopic"] = "station-pager",
    };
    private readonly FakeTimeProvider _time = new();
    private readonly RecordingHandler _handler = new();
    private readonly NtfyNotificationService _service;

    public NtfyNotificationServiceTests()
    {
        var db = new Mock<IDatabase>();
        db.Setup(d => d.GetSettingAsync(It.IsAny<string>()))
            .ReturnsAsync((string key) => _settings.TryGetValue(key, out var v) ? v : null);

        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(_handler, disposeHandler: false));

        _service = new NtfyNotificationService(_radio.Object, _transcription.Object, db.Object, factory.Object, _time,
            NullLogger<NtfyNotificationService>.Instance);
    }

    private static RadioEvent ToneOut(string label = "Station 1") => new()
    {
        Type = "TONE_OUT",
        Label = label,
        Frequency = 154.3025,
        AlphaTag = "Fire Dispatch",
        ToneA = 525.5,
        ToneB = 1092.4,
        Timestamp = "2026-10-24T12:00:00Z",
        TransmissionId = "log_1000",
    };

    private static CallLog Transcribed(string? text, string id = "log_1000", string? detectedTone = null) =>
        new(id, "2026-10-24T12:00:00Z", 154.3025, "Fire Dispatch", "", null, null, $"{id}.mp3", 20,
            text, detectedTone: detectedTone);

    // Raise a tone-out and complete its recording's transcription.
    private async Task PageAsync(string label = "Station 1", string? transcript = "Engine 3 respond to 12 Main St")
    {
        await _service.HandleEventAsync(ToneOut(label));
        await _service.HandleTranscriptionAsync(Transcribed(transcript));
    }

    private static string Title(CapturedRequest req)
    {
        using var json = JsonDocument.Parse(req.Body);
        return json.RootElement.GetProperty("title").GetString()!;
    }

    private static string Message(CapturedRequest req)
    {
        using var json = JsonDocument.Parse(req.Body);
        return json.RootElement.GetProperty("message").GetString()!;
    }

    [Fact]
    public async Task ToneOut_WaitsForTranscriptAndUsesItAsBody()
    {
        await _service.HandleEventAsync(ToneOut());
        Assert.Empty(_handler.Requests);

        await _service.HandleTranscriptionAsync(Transcribed("  Engine 3 respond to 12 Main St  "));

        var req = Assert.Single(_handler.Requests);
        Assert.Equal("https://ntfy.sh/", req.Uri.ToString());
        Assert.Null(req.Authorization);

        using var json = JsonDocument.Parse(req.Body);
        Assert.Equal("station-pager", json.RootElement.GetProperty("topic").GetString());
        Assert.Equal("Tone out: Station 1", json.RootElement.GetProperty("title").GetString());
        Assert.Equal(5, json.RootElement.GetProperty("priority").GetInt32());
        Assert.Equal("Engine 3 respond to 12 Main St", json.RootElement.GetProperty("message").GetString());
    }

    [Fact]
    public async Task MatchesByDetectedTone_WhenEventHasNoTransmission()
    {
        var e = ToneOut();
        e.TransmissionId = null;
        await _service.HandleEventAsync(e);

        await _service.HandleTranscriptionAsync(Transcribed("unrelated call", id: "log_2"));
        var other = Transcribed("wrong channel", id: "log_other", detectedTone: "Station 1");
        other.Frequency = 155.955;
        await _service.HandleTranscriptionAsync(other);
        Assert.Empty(_handler.Requests);

        await _service.HandleTranscriptionAsync(Transcribed("Medic 1 respond Main Street", id: "log_3", detectedTone: "Station 1"));
        Assert.Equal("Medic 1 respond Main Street", Message(Assert.Single(_handler.Requests)));
    }

    [Fact]
    public async Task TranscriptionOff_SendsToneDetailsRightAway()
    {
        _settings["EnableTranscription"] = "false";
        await PageAsync(transcript: null);

        var message = Message(Assert.Single(_handler.Requests));
        Assert.Contains("Fire Dispatch", message);
        Assert.Contains("154.3025 MHz", message);
        Assert.Contains("A 525.5 Hz / B 1092.4 Hz", message);
    }

    [Fact]
    public async Task NoTranscript_SendsDetailsAfterTimeout()
    {
        await _service.HandleEventAsync(ToneOut());
        _time.Advance(NtfyNotificationService.TranscriptTimeout);

        for (int i = 0; i < 100 && _handler.Requests.Count == 0; i++) await Task.Delay(20);
        Assert.Contains("154.3025 MHz", Message(Assert.Single(_handler.Requests)));

        // A late transcript doesn't send a second push.
        await _service.HandleTranscriptionAsync(Transcribed("Engine 3 respond to Main Street"));
        Assert.Single(_handler.Requests);
    }

    [Fact]
    public async Task Transcript_CancelsTimeoutFallback()
    {
        await PageAsync();
        _time.Advance(NtfyNotificationService.TranscriptTimeout);
        await Task.Delay(100);
        Assert.Single(_handler.Requests);
    }

    [Fact]
    public async Task CustomServerAndToken_AreUsed()
    {
        _settings["NtfyServerUrl"] = "https://ntfy.example.com/";
        _settings["NtfyToken"] = "tk_secret";
        _settings["NtfyPriority"] = "4";

        await PageAsync();

        var req = Assert.Single(_handler.Requests);
        Assert.Equal("https://ntfy.example.com/", req.Uri.ToString());
        Assert.Equal("Bearer tk_secret", req.Authorization);
        using var json = JsonDocument.Parse(req.Body);
        Assert.Equal(4, json.RootElement.GetProperty("priority").GetInt32());
    }

    [Fact]
    public async Task NonToneEvent_IsIgnored()
    {
        await _service.HandleEventAsync(new RadioEvent { Type = "MDC_PTT", Label = "Unit 12", TransmissionId = "log_1000" });
        await _service.HandleTranscriptionAsync(Transcribed("text"));
        Assert.Empty(_handler.Requests);
    }

    private static RadioEvent Emergency(int? unit = 1234) => new()
    {
        Type = "EMERGENCY",
        Label = unit.HasValue ? $"Emergency – Unit {unit}" : "Emergency",
        Frequency = 155.1,
        AlphaTag = "PD Main",
        UnitId = unit,
        Timestamp = "2026-10-24T12:00:00Z",
        TransmissionId = "log_2000",
    };

    [Fact]
    public async Task Emergency_IsSentImmediatelyWithoutTranscript()
    {
        await _service.HandleEventAsync(Emergency());

        var req = Assert.Single(_handler.Requests);
        using var json = JsonDocument.Parse(req.Body);
        Assert.Equal("EMERGENCY: PD Main", json.RootElement.GetProperty("title").GetString());
        Assert.Contains("Unit 1234", json.RootElement.GetProperty("message").GetString());
        Assert.Equal("sos", json.RootElement.GetProperty("tags")[0].GetString());

        // The transcript must not trigger a second push.
        await _service.HandleTranscriptionAsync(Transcribed("help", id: "log_2000", detectedTone: "EMRG"));
        Assert.Single(_handler.Requests);
    }

    [Fact]
    public async Task Emergency_RepeatWithinCooldown_IsSuppressed()
    {
        await _service.HandleEventAsync(Emergency());
        await _service.HandleEventAsync(Emergency());
        Assert.Single(_handler.Requests);

        await _service.HandleEventAsync(Emergency(unit: 99));
        Assert.Equal(2, _handler.Requests.Count);
    }

    [Theory]
    [InlineData("NtfyEnabled", "false")]
    [InlineData("NtfyTopic", "")]
    public async Task DisabledOrNoTopic_SendsNothing(string key, string value)
    {
        _settings[key] = value;
        await PageAsync();
        Assert.Empty(_handler.Requests);
    }

    [Fact]
    public async Task SameLabelOnAnotherChannelHasIndependentCooldown()
    {
        await PageAsync();
        var other = ToneOut();
        other.Frequency = 155.955;
        other.TransmissionId = "log_other";
        await _service.HandleEventAsync(other);
        var log = Transcribed("Second dispatch to Elm Street", id: "log_other");
        log.Frequency = other.Frequency;
        await _service.HandleTranscriptionAsync(log);
        Assert.Equal(2, _handler.Requests.Count);
    }

    [Fact]
    public async Task RepeatWithinCooldown_IsSuppressedPerToneSet()
    {
        await _service.HandleEventAsync(ToneOut("Station 1"));
        await _service.HandleEventAsync(ToneOut("Station 1"));
        await _service.HandleEventAsync(ToneOut("Station 2"));
        await _service.HandleTranscriptionAsync(Transcribed("Both stations respond to Main Street"));
        Assert.Equal("Tone out: Station 1, Station 2", Title(Assert.Single(_handler.Requests)));

        _time.Advance(NtfyNotificationService.Cooldown);
        await PageAsync("Station 1");
        Assert.Equal(2, _handler.Requests.Count);
    }

    private static string? Click(CapturedRequest req)
    {
        using var json = JsonDocument.Parse(req.Body);
        return json.RootElement.TryGetProperty("click", out var click) ? click.GetString() : null;
    }

    [Theory]
    [InlineData("https://scanner.example.com/", "https://scanner.example.com/?call=log_1000")]
    [InlineData("scanner.local:8080", "http://scanner.local:8080/?call=log_1000")]
    [InlineData("https://example.com/scanner", "https://example.com/scanner/?call=log_1000")]
    [InlineData("", null)]
    [InlineData("javascript://alert", null)]
    public async Task ToneOut_LinksToItsCall(string address, string? expected)
    {
        _settings["NtfyClickUrl"] = address;
        await PageAsync();
        Assert.Equal(expected, Click(Assert.Single(_handler.Requests)));
    }

    [Fact]
    public async Task ToneOutWithoutTransmission_LinksToTheMatchedRecording()
    {
        _settings["NtfyClickUrl"] = "http://scanner.local";
        var e = ToneOut();
        e.TransmissionId = null;
        await _service.HandleEventAsync(e);
        await _service.HandleTranscriptionAsync(Transcribed("Medic 1 respond Main Street", id: "log_3", detectedTone: "Station 1"));
        Assert.Equal("http://scanner.local/?call=log_3", Click(Assert.Single(_handler.Requests)));
    }

    [Fact]
    public async Task EmergencyLinksToItsCall_AndTestOpensTheApp()
    {
        _settings["NtfyClickUrl"] = "http://scanner.local";
        await _service.HandleEventAsync(Emergency());
        await _service.SendTestAsync();
        Assert.Equal(new[] { "http://scanner.local/?call=log_2000", "http://scanner.local/" }, _handler.Requests.Select(Click));
    }

    [Fact]
    public async Task HttpFailure_IsSwallowed()
    {
        _handler.Status = HttpStatusCode.InternalServerError;
        await RunRetriesAsync(PageAsync());
        Assert.Equal(3, _handler.Attempts); // the first try and two retries

        _handler.Throw = true;
        await RunRetriesAsync(PageAsync("Station 2"));
        Assert.Equal(6, _handler.Attempts);
    }

    [Fact]
    public async Task FailedPush_IsRetriedUntilItGoesThrough()
    {
        _handler.Throw = true;
        var page = PageAsync();
        Assert.Equal(1, _handler.Attempts);
        _handler.Throw = false;
        await RunRetriesAsync(page);
        Assert.Single(_handler.Requests);
        Assert.Equal(2, _handler.Attempts);
    }

    [Fact]
    public async Task RejectedPush_IsNotRetried()
    {
        _handler.Status = HttpStatusCode.Forbidden;
        await PageAsync();
        Assert.Equal(1, _handler.Attempts);
    }

    private async Task RunRetriesAsync(Task send)
    {
        for (int i = 0; i < 200 && !send.IsCompleted; i++)
        {
            _time.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(5);
        }
        await send;
    }

    // A recording that starts some seconds after the page's own (which is 20 s long).
    private static CallLog Later(double seconds, string? text, string id = "log_2000", double frequency = 154.3025)
    {
        var log = Transcribed(text, id);
        log.Timestamp = new DateTime(2026, 10, 24, 12, 0, 0, DateTimeKind.Utc).AddSeconds(seconds).ToString("o");
        log.Frequency = frequency;
        return log;
    }

    private async Task WaitForRequestAsync()
    {
        for (int i = 0; i < 100 && _handler.Requests.Count == 0; i++) await Task.Delay(20);
    }

    [Fact]
    public async Task TonesOnly_WaitsForTheDispatchInTheNextRecording()
    {
        _settings["NtfyClickUrl"] = "http://scanner.local";
        await PageAsync(transcript: "Beep.");
        await _service.HandleTranscriptionAsync(Later(22, "Engine 9 respond to Elm Street", "log_x", 155.955)); // another channel
        await _service.HandleTranscriptionAsync(Later(-600, "An old call transcribed again", "log_old"));
        await _service.HandleTranscriptionAsync(Later(51, "Too late to be the dispatch", "log_late"));
        await _service.HandleTranscriptionAsync(Later(22, "Fire.", "log_noise"));
        Assert.Empty(_handler.Requests);

        await _service.HandleTranscriptionAsync(Later(25, "Rescue 1 respond to 12 Example Street"));
        var req = Assert.Single(_handler.Requests);
        Assert.Equal("Rescue 1 respond to 12 Example Street", Message(req));
        Assert.Equal("http://scanner.local/?call=log_2000", Click(req));

        // The fallback no longer fires.
        _time.Advance(NtfyNotificationService.TranscriptTimeout);
        await Task.Delay(100);
        Assert.Single(_handler.Requests);
    }

    [Fact]
    public async Task DispatchTranscribedBeforeTheTones_IsUsed()
    {
        await _service.HandleEventAsync(ToneOut());
        await _service.HandleTranscriptionAsync(Later(35, "Copy that we are on scene", "log_3000"));
        await _service.HandleTranscriptionAsync(Later(22, "Rescue 1 respond to 12 Example Street"));
        Assert.Empty(_handler.Requests);

        await _service.HandleTranscriptionAsync(Transcribed("."));
        Assert.Equal("Rescue 1 respond to 12 Example Street", Message(Assert.Single(_handler.Requests)));
    }

    [Fact]
    public async Task NoDispatch_SendsOnePushWithDetailsForTheRecording()
    {
        await _service.HandleEventAsync(ToneOut("Station 1"));
        await _service.HandleEventAsync(ToneOut("Station 2"));
        await _service.HandleTranscriptionAsync(Transcribed("Beep."));
        _time.Advance(NtfyNotificationService.DispatchTimeout);
        await WaitForRequestAsync();
        await Task.Delay(100);

        var req = Assert.Single(_handler.Requests);
        Assert.Equal("Tone out: Station 1, Station 2", Title(req));
        Assert.StartsWith("No dispatch heard\n", Message(req));
        Assert.Contains("154.3025 MHz", Message(req));
        Assert.DoesNotContain("Beep", Message(req));
    }

    [Fact]
    public async Task BackToBackPages_ShareTheDispatchThatFollows()
    {
        await PageAsync("Station 1", "Fire.");
        var second = ToneOut("Station 2");
        second.TransmissionId = "log_1500";
        second.Timestamp = "2026-10-24T12:00:24Z";
        await _service.HandleEventAsync(second);
        await _service.HandleTranscriptionAsync(Later(22, "Fire.", "log_1500"));
        await _service.HandleTranscriptionAsync(Later(45, "Station 1 and Station 2 respond to 12 Example Street"));

        Assert.Equal("Tone out: Station 1, Station 2", Title(Assert.Single(_handler.Requests)));
    }

    [Theory]
    [InlineData(1092.4)] // the pair's second tone
    [InlineData(526.0)]  // its first
    public async Task SingleToneThatIsHalfOfAPair_IsLeftOut(double tone)
    {
        var single = ToneOut("Station 9");
        single.ToneA = tone;
        single.ToneB = 0;
        await _service.HandleEventAsync(single);
        await PageAsync("Station 1");
        Assert.Equal("Tone out: Station 1", Title(Assert.Single(_handler.Requests)));
    }

    [Fact]
    public async Task SendTest_IgnoresEnabledSwitchAndReportsStatus()
    {
        _settings["NtfyEnabled"] = "false";
        var (ok, _) = await _service.SendTestAsync();
        Assert.True(ok);
        Assert.Single(_handler.Requests);

        _handler.Status = HttpStatusCode.Forbidden;
        var (failed, message) = await _service.SendTestAsync();
        Assert.False(failed);
        Assert.Contains("403", message);
    }

    [Fact]
    public async Task SendTest_WithoutTopic_Fails()
    {
        _settings["NtfyTopic"] = "";
        var (ok, _) = await _service.SendTestAsync();
        Assert.False(ok);
        Assert.Empty(_handler.Requests);
    }

    [Fact]
    public async Task Start_SubscribesToRadioAndTranscriptionEvents()
    {
        await _service.StartAsync(CancellationToken.None);
        _radio.Raise(r => r.OnNewEvent += null, ToneOut());
        await Task.Delay(100);
        _transcription.Raise(t => t.OnTranscriptionCompleted += null, Transcribed("Engine 3 respond to Main Street"));

        // Both handlers hand off to the thread pool; wait for the push to land.
        for (int i = 0; i < 100 && _handler.Requests.Count == 0; i++) await Task.Delay(20);
        Assert.Single(_handler.Requests);
    }

    private record CapturedRequest(Uri Uri, string? Authorization, string Body);

    private class RecordingHandler : HttpMessageHandler
    {
        public List<CapturedRequest> Requests { get; } = new();
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public bool Throw { get; set; }
        public int Attempts { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Attempts++;
            if (Throw) throw new HttpRequestException("network down");
            var body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(ct);
            lock (Requests) Requests.Add(new CapturedRequest(request.RequestUri!, request.Headers.Authorization?.ToString(), body));
            return new HttpResponseMessage(Status) { Content = new StringContent("") };
        }
    }
}
