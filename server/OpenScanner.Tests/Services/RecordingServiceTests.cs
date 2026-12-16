using Microsoft.Extensions.Logging;
using Moq;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;
using OpenScanner.Server.Services;
using Xunit;

namespace OpenScanner.Tests;

public class RecordingServiceTests
{
    private readonly Mock<IDatabase> _db = new();
    private readonly Mock<ITranscriptionService> _transcription = new();
    private readonly RecordingService _service;

    public RecordingServiceTests()
    {
        var lf = LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Critical));
        var gps = new GpsService(lf.CreateLogger<GpsService>());
        _service = new RecordingService(
            _db.Object, lf.CreateLogger<RecordingService>(), _transcription.Object, gps);
    }

    private static Channel Chan(double freq = 155.0) => new(freq, "Test", "Test channel");

    [Fact]
    public async Task StopEncryptedRecording_DiscardsOneThatJustStarted()
    {
        _service.StartParallelRecording(Chan(156.1), 1, 2, null);
        _service.ProcessAudio(156.1, new byte[200_000]); // long enough to be kept otherwise
        _service.StopEncryptedRecording(156.1, null);
        await _service.WhenFinalized();

        Assert.False(_service.IsChannelRecording(156.1));
        Assert.Empty(Directory.GetFiles(OpenScanner.Server.AppPaths.RecordingsDir, "rec_*_156.1.*"));
    }

    [Fact]
    public void IsRecording_IsFalseInitially()
    {
        Assert.False(_service.IsRecording);
    }

    [Fact]
    public void StartRecording_SetsIsRecording()
    {
        _service.StartRecording(Chan(), 1, 2, new LinkedList<byte[]>());
        try
        {
            Assert.True(_service.IsRecording);
        }
        finally
        {
            _service.StopRecording(Chan(), null); // short -> aborts and cleans up file
        }
    }

    [Fact]
    public void StartRecording_WhenAlreadyRecording_IsIgnored()
    {
        _service.StartRecording(Chan(), 1, 2, new LinkedList<byte[]>());
        try
        {
            // Second start must not replace the active stream.
            _service.StartRecording(Chan(999.0), 3, 4, new LinkedList<byte[]>());
            Assert.True(_service.IsRecording);
        }
        finally
        {
            _service.StopRecording(Chan(), null);
        }
    }

    [Fact]
    public void StopRecording_WhenNotRecording_DoesNothing()
    {
        _service.StopRecording(Chan(), null); // should be a no-op, no throw

        Assert.False(_service.IsRecording);
        _db.Verify(d => d.SaveTransmissionAsync(It.IsAny<CallLog>()), Times.Never);
    }

    [Fact]
    public async Task StopRecording_ShortRecording_AbortsWithoutSavingOrLogging()
    {
        var newLogs = 0;
        _service.OnNewLog += _ => newLogs++;

        _service.StartRecording(Chan(), 1, 2, new LinkedList<byte[]>());
        _service.StopRecording(Chan(), null); // ~0s duration -> aborted
        await _service.WhenFinalized().WaitAsync(TimeSpan.FromSeconds(30));

        Assert.False(_service.IsRecording);
        Assert.Equal(0, newLogs);
        _db.Verify(d => d.SaveTransmissionAsync(It.IsAny<CallLog>()), Times.Never);
        _transcription.Verify(t => t.QueueTranscription(It.IsAny<CallLog>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public void ProcessAudio_WhenNotRecording_IsSafeNoOp()
    {
        // Neither legacy nor parallel forms should throw when nothing is recording.
        _service.ProcessAudio(new byte[3200]);
        _service.ProcessAudio(155.0, new byte[3200]);

        Assert.False(_service.IsRecording);
    }

    [Fact]
    public void StopParallelRecording_UnknownFrequency_DoesNothing()
    {
        _service.StopParallelRecording(999.0, null); // no throw

        _db.Verify(d => d.SaveTransmissionAsync(It.IsAny<CallLog>()), Times.Never);
    }

    [Fact]
    public void IsChannelRecording_TracksParallelRecordings()
    {
        Assert.False(_service.IsChannelRecording(155.0));

        _service.StartParallelRecording(Chan(155.0), 1, 2, new LinkedList<byte[]>());
        try
        {
            Assert.True(_service.IsChannelRecording(155.0));
            Assert.False(_service.IsChannelRecording(156.0));
        }
        finally
        {
            _service.StopParallelRecording(155.0, null); // short -> aborts
        }

        Assert.False(_service.IsChannelRecording(155.0));
    }

    [Fact]
    public void CurrentRecordingId_IsNullWhenIdle()
    {
        Assert.Null(_service.CurrentRecordingId);
    }

    [Fact]
    public async Task CurrentRecordingId_LegacyRecording_MatchesFinalizedLogId()
    {
        CallLog? saved = null;
        _db.Setup(d => d.SaveTransmissionAsync(It.IsAny<CallLog>()))
           .Callback<CallLog>(l => saved = l)
           .Returns(Task.CompletedTask);

        _service.StartRecording(Chan(), 1, 2, new LinkedList<byte[]>());

        // The id observed mid-recording (used to link coincident events) must equal
        // the id of the finalized CallLog for a long-enough recording.
        var liveId = _service.CurrentRecordingId;
        Assert.NotNull(liveId);
        Assert.StartsWith("log_", liveId);

        // Feed enough audio to clear the length minimum, then wait out the 0.5s floor.
        _service.ProcessAudio(new byte[RecordingService.MinRecordingBytes]);
        Thread.Sleep(600);
        _service.StopRecording(Chan(), "Station 1");
        await _service.WhenFinalized().WaitAsync(TimeSpan.FromSeconds(30));

        Assert.NotNull(saved);
        Assert.Equal(liveId, saved!.Id);
        Assert.Null(_service.CurrentRecordingId);
    }

    [Fact]
    public void CurrentRecordingId_ParallelRecording_ReturnsMostRecentActive()
    {
        _service.StartParallelRecording(Chan(155.0), 1, 2, new LinkedList<byte[]>());
        try
        {
            var id = _service.CurrentRecordingId;
            Assert.NotNull(id);
            Assert.StartsWith("log_", id);
        }
        finally
        {
            _service.StopParallelRecording(155.0, null); // short -> aborts
        }

        Assert.Null(_service.CurrentRecordingId);
    }

    [Fact]
    public async Task ParallelRecording_AppendSpeaker_BuildsOrderedSpeakerChain()
    {
        CallLog? saved = null;
        _db.Setup(d => d.SaveTransmissionAsync(It.IsAny<CallLog>()))
           .Callback<CallLog>(l => saved = l)
           .Returns(Task.CompletedTask);

        // First talker seeded by StartParallelRecording; subsequent talkers appended.
        _service.StartParallelRecording(Chan(155.0), 1, 2, new LinkedList<byte[]>());
        _service.AppendSpeaker(155.0, 2);
        _service.AppendSpeaker(155.0, 2); // consecutive repeat -> de-duped
        _service.AppendSpeaker(155.0, 1);

        // Feed enough audio to clear the length minimum, then wait out the 0.5s floor.
        _service.ProcessAudio(155.0, new byte[RecordingService.MinRecordingBytes]);
        Thread.Sleep(600);
        _service.StopParallelRecording(155.0, null);
        await _service.WhenFinalized().WaitAsync(TimeSpan.FromSeconds(30));

        Assert.NotNull(saved);
        Assert.Equal("1 → 2 → 1", saved!.SpeakerChain);
    }

    [Fact]
    public async Task StopParallelRecording_ReturnsBeforeFinalizing()
    {
        // The stop is called from the SDR read loop; it must not wait for ffmpeg or the DB.
        var gate = new ManualResetEventSlim();
        _db.Setup(d => d.SaveTransmissionAsync(It.IsAny<CallLog>()))
           .Callback<CallLog>(_ => gate.Wait(TimeSpan.FromSeconds(30)))
           .Returns(Task.CompletedTask);

        _service.StartParallelRecording(Chan(155.0), 1, 2, new LinkedList<byte[]>());
        _service.ProcessAudio(155.0, new byte[RecordingService.MinRecordingBytes]);
        Thread.Sleep(600);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        _service.StopParallelRecording(155.0, null);
        sw.Stop();

        Assert.False(_service.IsChannelRecording(155.0));
        Assert.True(sw.ElapsedMilliseconds < 200, $"Stop blocked for {sw.ElapsedMilliseconds} ms");
        gate.Set();
        await _service.WhenFinalized().WaitAsync(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void StartParallelRecording_SameFrequencyTwice_IsIgnored()
    {
        _service.StartParallelRecording(Chan(155.0), 1, 2, new LinkedList<byte[]>());
        try
        {
            _service.StartParallelRecording(Chan(155.0), 3, 4, new LinkedList<byte[]>());
            Assert.True(_service.IsChannelRecording(155.0));
        }
        finally
        {
            _service.StopParallelRecording(155.0, null);
        }
    }

    private static byte[] Noise(double seconds, double level, Random rng)
    {
        int n = (int)(seconds * 48000);
        var b = new byte[n * 2];
        for (int i = 0; i < n; i++)
        {
            short s = (short)(level * 32767 * (rng.NextDouble() * 2 - 1));
            b[2 * i] = (byte)s; b[2 * i + 1] = (byte)(s >> 8);
        }
        return b;
    }

    [Theory]
    [InlineData(null, false)]       // analog static: dropped
    [InlineData("Station 1", true)] // a tone-out is steady too, and always kept
    public async Task AnalogStaticOnlyClip_IsDropped_UnlessItCarriesATone(string? tone, bool kept)
    {
        var analog = new Channel(155.0, "Analog", "Test") { Mode = "NFM" };
        _service.StartParallelRecording(analog, null, null, null);
        _service.ProcessAudio(155.0, Noise(2.0, 0.3, new Random(5)));
        Thread.Sleep(600);
        _service.StopParallelRecording(155.0, tone);
        await _service.WhenFinalized().WaitAsync(TimeSpan.FromSeconds(30));

        _db.Verify(d => d.SaveTransmissionAsync(It.IsAny<CallLog>()), kept ? Times.Once() : Times.Never());
    }

    [Fact]
    public async Task FilteredNfmRecordingIsTheFileQueuedForTranscription()
    {
        var channel = new Channel(154.19, "Dispatch", "", "NFM");
        var filter = OpenScanner.Server.Devices.ChannelPipeline.CreateNoiseReducer(channel)!;
        _service.StartParallelRecording(channel, null, null, null);
        var rng = new Random(19);
        foreach (var level in new[] { 0.02, 0.4, 0.02, 0.3 })
            _service.ProcessAudio(channel.Frequency, filter.Process(Noise(0.5, level, rng), "moderate"));
        await Task.Delay(600);
        _service.StopParallelRecording(channel.Frequency, null);
        await _service.WhenFinalized().WaitAsync(TimeSpan.FromSeconds(30));

        var saved = Assert.Single(_db.Invocations, i => i.Method.Name == "SaveTransmissionAsync");
        var log = Assert.IsType<CallLog>(saved.Arguments[0]);
        var path = Path.Combine(OpenScanner.Server.AppPaths.RecordingsDir, log.AudioPath!);
        Assert.True(File.Exists(path));
        _transcription.Verify(t => t.QueueTranscription(log, path), Times.Once);
    }

    [Fact]
    public async Task DigitalClips_AreNeverJudgedAsStatic()
    {
        // dsd-fme output can be steady (e.g. a long held tone); the check is analog-only.
        _service.StartParallelRecording(Chan(155.0), null, null, null); // P25
        _service.ProcessAudio(155.0, Noise(2.0, 0.3, new Random(5)));
        Thread.Sleep(600);
        _service.StopParallelRecording(155.0, null);
        await _service.WhenFinalized().WaitAsync(TimeSpan.FromSeconds(30));

        _db.Verify(d => d.SaveTransmissionAsync(It.IsAny<CallLog>()), Times.Once);
    }

    [Fact]
    public void RecordingsThatStartTogether_GetDifferentIds()
    {
        var starts = Enumerable.Range(0, 1000).AsParallel().Select(_ => _service.NextStartTime()).ToList();
        Assert.Equal(starts.Count, starts.Distinct().Count());
    }
}
