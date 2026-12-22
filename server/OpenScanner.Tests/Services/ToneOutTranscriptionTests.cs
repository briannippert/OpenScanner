using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;
using OpenScanner.Server.Services;
using Xunit;

namespace OpenScanner.Tests.Services;

/// <summary>
/// After paging tones Whisper can echo the channel prompt instead of hearing the dispatch, so the
/// remote backend tries a tone recording again without one.
/// </summary>
public class ToneOutTranscriptionTests
{
    private const string Dispatch = "Engine 2 respond to 7 Example Road for a fire alarm";

    private static (string? Text, List<bool> Prompted) Transcribe(string? tone, string withPrompt, string withoutPrompt)
    {
        var db = new Mock<IDatabase>();
        db.Setup(d => d.GetSettingAsync("EnableTranscription")).ReturnsAsync("true");
        db.Setup(d => d.GetSettingAsync("TranscriptionBackend")).ReturnsAsync("remote");
        db.Setup(d => d.GetSettingAsync("RemoteTranscriptionUrl")).ReturnsAsync("http://whisper.test");
        var config = new ConfigurationBuilder().Build();

        var prompted = new List<bool>();
        var http = new StubHttpHandler(request =>
        {
            var hasPrompt = ((MultipartFormDataContent)request.Content!).Any(p => p.Headers.ContentDisposition!.Name!.Trim('"') == "prompt");
            prompted.Add(hasPrompt);
            return StubHttpHandler.Json(JsonSerializer.Serialize(new { text = hasPrompt ? withPrompt : withoutPrompt }));
        });
        var remote = new RemoteTranscriptionClient(http.Factory(), db.Object, config, Mock.Of<ILogger<RemoteTranscriptionClient>>());
        using var service = new WhisperTranscriptionService(db.Object, Mock.Of<ILogger<WhisperTranscriptionService>>(), config, remote);

        var raw = Path.Combine(Path.GetTempPath(), $"tone_{Guid.NewGuid():N}.raw");
        File.WriteAllBytes(raw, new byte[96000]);
        try
        {
            var log = new CallLog { Id = "tx1", AlphaTag = "Fire", Frequency = 155, DetectedTone = tone };
            return (service.TranscribeAudio(raw, log), prompted);
        }
        finally { File.Delete(raw); }
    }

    [Theory]
    [InlineData("Fire radio.", Dispatch, Dispatch)]
    [InlineData("Fire radio.\n Rescue 1 is on scene", Dispatch, Dispatch)] // most of it was skipped
    [InlineData("Fire radio.", "*phone rings*", "Fire radio.")]            // only tones
    [InlineData("Fire radio, " + Dispatch, "Engine 2 respond to Example", "Fire radio, " + Dispatch)]
    public void TonesWithoutAClearDispatch_AreTriedAgainWithoutThePrompt(string first, string second, string expected)
    {
        var (text, prompted) = Transcribe("Station 1", first, second);
        Assert.Equal(expected, text);
        Assert.Equal([true, false], prompted);
    }

    [Theory]
    [InlineData("Station 1", Dispatch)]
    [InlineData(null, "Fire radio.")]
    [InlineData("EMRG", "Fire radio.")]
    public void OtherRecordings_AreTranscribedOnce(string? tone, string first)
    {
        var (text, prompted) = Transcribe(tone, first, "Something else that is much longer than that");
        Assert.Equal(first, text);
        Assert.Equal([true], prompted);
    }
}
