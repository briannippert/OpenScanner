using System.Collections.Concurrent;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Services;
using Xunit;

namespace OpenScanner.Tests.Services;

/// <summary>Which whisper model a call is transcribed with when the selected one is not installed.</summary>
public sealed class WhisperModelsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("whisper-models-").FullName;
    private readonly ConcurrentDictionary<string, string> _settings = new();
    private readonly FakeTimeProvider _time = new();
    private readonly Mock<IDatabase> _db = new();
    private volatile string? _failure = "no route.";
    private int _downloads;

    public WhisperModelsTests()
    {
        _db.Setup(d => d.GetSettingAsync(It.IsAny<string>()))
            .ReturnsAsync((string key) => _settings.GetValueOrDefault(key)!);
        _db.Setup(d => d.SetSettingAsync(It.IsAny<string>(), It.IsAny<string>()))
            .Callback((string key, string value) => _settings[key] = value)
            .Returns(Task.CompletedTask);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Status => _settings.GetValueOrDefault(WhisperModels.StatusKey) ?? "";

    private WhisperModels Create(Func<string, string, string?>? download = null) =>
        new(_db.Object, NullLogger.Instance, _time, () => _dir, download ?? Download);

    private string? Download(string model, string dir)
    {
        Interlocked.Increment(ref _downloads);
        // Written even on failure, like a transfer that stops halfway.
        File.WriteAllText(Path.Combine(dir, $"ggml-{model}.bin"), "weights");
        return _failure;
    }

    private void Install(string model) => File.WriteAllText(Path.Combine(_dir, $"ggml-{model}.bin"), "weights");

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition());
    }

    [Fact]
    public async Task FailedDownload_KeepsUsingTheLastWorkingModel()
    {
        Install("large-v3-turbo-q5_0");
        Install("tiny.en");
        var models = Create();
        models.MarkWorking("tiny.en");

        Assert.Equal("tiny.en", models.Acquire("base.en"));
        await Until(() => Status.StartsWith("fallback:"));

        Assert.Equal("fallback:base.en: Could not download base.en: no route. Using tiny.en until it downloads.", Status);
        Assert.Equal("tiny.en", models.Acquire("base.en"));
        // Remembered across a restart.
        Assert.Equal("tiny.en", Create().Acquire("base.en"));
        // That one downloads in the background too. Let it finish before the folder is deleted.
        await Until(() => _downloads == 2 && !Directory.Exists(Path.Combine(_dir, ".download")));
    }

    [Fact]
    public async Task SwitchesToTheSelectedModelOnceItDownloads()
    {
        Install("tiny.en");
        _failure = null;
        var models = Create();

        Assert.Equal("tiny.en", models.Acquire("base.en"));
        await Until(() => Status == "ready:base.en");

        Assert.Equal("base.en", models.Acquire("base.en"));
    }

    [Fact]
    public void NothingInstalled_WaitsBetweenAttemptsAndNeverUsesAPartialFile()
    {
        var models = Create();

        Assert.Null(models.Acquire("base.en"));
        Assert.Null(models.Acquire("base.en"));
        Assert.Equal(1, _downloads);
        Assert.Equal("error:base.en: Could not download base.en: no route. Calls are not being transcribed.", Status);

        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.Null(models.Acquire("base.en"));
        Assert.Equal(2, _downloads);

        // The second wait is longer.
        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.Null(models.Acquire("base.en"));
        Assert.Equal(2, _downloads);

        _failure = null;
        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal("base.en", models.Acquire("base.en"));
        Assert.Equal("ready:base.en", Status);
    }

    [Fact]
    public async Task PickingTheModelAgain_RetriesRightAway()
    {
        var models = Create();
        Assert.Null(models.Acquire("base.en"));

        _failure = null;
        models.Prepare("base.en");
        await Until(() => Status == "ready:base.en");
        Assert.Equal(2, _downloads);
    }

    [Fact]
    public async Task DownloadEndingAfterAnotherModelWasPicked_LeavesItsStatusAlone()
    {
        Install("tiny.en");
        using var started = new ManualResetEventSlim();
        using var finish = new ManualResetEventSlim();
        var models = Create((_, _) => { started.Set(); finish.Wait(); return "no route."; });

        models.Prepare("base.en");
        Assert.True(started.Wait(5000));
        models.Prepare("tiny.en");
        finish.Set();
        await Until(() => !Directory.Exists(Path.Combine(_dir, ".download")));
        await Task.Delay(50);

        Assert.Equal("ready:tiny.en", Status);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(4, 8)]
    [InlineData(7, 60)]
    [InlineData(5000, 60)]
    public void RetryDelay_DoublesUpToAnHour(int failures, int minutes) =>
        Assert.Equal(TimeSpan.FromMinutes(minutes), WhisperModels.RetryDelay(failures));

    [Fact]
    public void DescribeFailure_NamesTheCause()
    {
        Assert.Contains("certificate", WhisperModels.DescribeFailure(
            "  0  0\r\ncurl: (60) SSL certificate OpenSSL verify result: unable to get local issuer certificate (20)\nMore details here: https://curl.se\n", 1));
        Assert.Equal("curl: (6) Could not resolve host: huggingface.co.", WhisperModels.DescribeFailure(
            "curl: (28) Timeout\nWarning: retrying\ncurl: (6) Could not resolve host: huggingface.co\n", 1));
        Assert.Equal("the download script exited with code 3.", WhisperModels.DescribeFailure("", 3));
    }
}
