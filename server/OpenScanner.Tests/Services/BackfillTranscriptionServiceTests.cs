using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using OpenScanner.Server;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;
using OpenScanner.Server.Services;
using Xunit;

namespace OpenScanner.Tests.Services;

// Points OPENSCANNER_HOME at a temp dir for the recordings, so it must not run beside AppPathsTests.
[Collection(nameof(AppPathsCollection))]
public class BackfillTranscriptionServiceTests : IDisposable
{
    private readonly string? _originalHome = Environment.GetEnvironmentVariable(AppPaths.HomeEnvVar);
    private readonly string _home = Path.Combine(Path.GetTempPath(), "os-backfill-" + Guid.NewGuid().ToString("N"));
    private readonly Mock<IDatabase> _db = new();
    private readonly Mock<ITranscriptionService> _transcription = new();
    private readonly BackfillTranscriptionService _service;

    public BackfillTranscriptionServiceTests()
    {
        Environment.SetEnvironmentVariable(AppPaths.HomeEnvVar, _home);
        Directory.CreateDirectory(AppPaths.RecordingsDir);
        _transcription.Setup(t => t.GetQueueStatus()).Returns(new TranscriptionQueueStatus(0, 1));
        _service = new BackfillTranscriptionService(_db.Object, _transcription.Object, NullLogger<BackfillTranscriptionService>.Instance);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(AppPaths.HomeEnvVar, _originalHome);
        try { Directory.Delete(_home, recursive: true); } catch (IOException) { }
    }

    private CallLog Clip(string id, string? audio, bool createFile = true)
    {
        if (audio != null && createFile) File.WriteAllBytes(Path.Combine(AppPaths.RecordingsDir, audio), [0]);
        return new CallLog { Id = id, AudioPath = audio };
    }

    private void Pending(params CallLog[] clips) =>
        _db.Setup(d => d.GetUntranscribedSinceAsync(It.IsAny<DateTime>())).ReturnsAsync(clips);

    private async Task<BackfillStatus> RunToEnd()
    {
        Assert.True(_service.Start());
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (_service.GetStatus().Running)
        {
            Assert.True(DateTime.UtcNow < deadline, "backfill did not finish");
            await Task.Delay(10);
        }
        return _service.GetStatus();
    }

    [Fact]
    public void IdleBeforeStart()
    {
        var status = _service.GetStatus();
        Assert.False(status.Running);
        Assert.Equal(0, status.Total);
    }

    [Fact]
    public async Task NothingPending_SaysSo()
    {
        Pending();
        var status = await RunToEnd();

        Assert.Equal(0, status.Total);
        Assert.Contains("Nothing to backfill", status.Message);
        Assert.NotNull(status.FinishedUtc);
    }

    [Fact]
    public async Task CountsSuccessesAndEveryKindOfFailure()
    {
        var good = Clip("1", "good.wav");
        var rejected = Clip("2", "rejected.wav");
        var throws = Clip("3", "throws.wav");
        Pending(good, rejected, throws, Clip("4", "missing.wav", createFile: false), Clip("5", null));

        _transcription.Setup(t => t.RetranscribeAsync(good, It.IsAny<string>())).ReturnsAsync(true);
        _transcription.Setup(t => t.RetranscribeAsync(rejected, It.IsAny<string>())).ReturnsAsync(false);
        _transcription.Setup(t => t.RetranscribeAsync(throws, It.IsAny<string>())).ThrowsAsync(new IOException("boom"));

        var status = await RunToEnd();

        Assert.Equal(5, status.Total);
        Assert.Equal(5, status.Processed);
        Assert.Equal(1, status.Succeeded);
        Assert.Equal(4, status.Failed);
        Assert.Null(status.Current);
        Assert.Equal("Done. 1 transcribed, 4 failed of 5.", status.Message);
        _transcription.Verify(t => t.RetranscribeAsync(good, Path.Combine(AppPaths.RecordingsDir, "good.wav")));
    }

    [Fact]
    public async Task DatabaseFailure_IsReported()
    {
        _db.Setup(d => d.GetUntranscribedSinceAsync(It.IsAny<DateTime>())).ThrowsAsync(new InvalidOperationException("db gone"));
        var status = await RunToEnd();

        Assert.False(status.Running);
        Assert.Equal("Error: db gone", status.Message);
    }

    [Fact]
    public async Task OnlyOneRunAtATime_AndStopEndsIt()
    {
        var release = new TaskCompletionSource<bool>();
        Pending(Clip("1", "a.wav"), Clip("2", "b.wav"));
        _transcription.Setup(t => t.RetranscribeAsync(It.IsAny<CallLog>(), It.IsAny<string>())).Returns(release.Task);

        Assert.True(_service.Start());
        Assert.False(_service.Start());

        _service.Stop();
        release.SetResult(true);

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (_service.GetStatus().Running)
        {
            Assert.True(DateTime.UtcNow < deadline, "backfill did not stop");
            await Task.Delay(10);
        }

        var status = _service.GetStatus();
        Assert.StartsWith("Stopped.", status.Message);
        Assert.True(status.Processed < 2);

        // A stopped job can be started again.
        Assert.Equal(2, (await RunToEnd()).Total);
    }

    [Fact]
    public void StopWhenIdle_DoesNothing()
    {
        _service.Stop();
        Assert.False(_service.GetStatus().Running);
        Assert.Null(_service.GetStatus().Message);
    }
}
