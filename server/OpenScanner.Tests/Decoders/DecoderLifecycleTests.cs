using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using OpenScanner.Server.Decoders;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;
using Xunit;

namespace OpenScanner.Tests.Decoders;

/// <summary>How decoder processes start, end and restart.</summary>
public class DecoderLifecycleTests
{
    /// <summary>A decoder that runs a shell command and writes the shell's pid to a file.</summary>
    private sealed class ShellDecoder(string command, string pidFile) : DSDBase(NullLogger.Instance)
    {
        public override string GetCommandLine(Channel channel) => $"echo $$ > '{pidFile}'; {command}";
    }

    private static readonly Channel Channel = new() { Frequency = 155.0, AlphaTag = "Test", Mode = "NFM" };

    /// <summary>
    /// When dsd-fme exits, stderr is at end of stream and every read returns null at once. The
    /// metadata reader looped on that, pinning a core until the scan was stopped.
    /// </summary>
    [Fact]
    public async Task MetadataReader_EndsAtEndOfStream()
    {
        var decoder = new WFM(NullLogger<WFM>.Instance);
        var lines = new List<string>();
        decoder.OnMetadata += lines.Add;

        var read = decoder.ReadMetadataForTest(new StreamReader(new MemoryStream("one\ntwo\n"u8.ToArray())));

        Assert.Same(read, await Task.WhenAny(read, Task.Delay(5000)));
        Assert.Equal(new[] { "one", "two" }, lines);
    }

    /// <summary>
    /// What a decoder printed just before it exited still counts. The readers used to be cancelled
    /// at exit, which dropped most of it, call IDs included.
    /// </summary>
    [Fact]
    public async Task OutputWrittenJustBeforeExit_IsAllRead()
    {
        if (OperatingSystem.IsWindows()) return;
        var decoder = new ShellDecoder("for i in $(seq 400); do echo line$i >&2; done; head -c 200000 /dev/zero", "/dev/null");
        int lines = 0;
        long bytes = 0;
        decoder.OnMetadata += _ => { lines++; Thread.SpinWait(2000); };
        decoder.OnAudio += chunk => bytes += chunk.Length;

        await decoder.StartAsync(Channel, CancellationToken.None);

        Assert.Equal((400, 200000L), (lines, bytes));
    }

    /// <summary>A leftover process holding the pipes open must not keep an exited decoder from restarting.</summary>
    [Fact]
    public async Task PipeHeldOpenAfterExit_DoesNotBlock()
    {
        if (OperatingSystem.IsWindows()) return;
        var decoder = new ShellDecoder("sleep 20 & exit 0", "/dev/null");
        await decoder.StartAsync(Channel, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
    }

    /// <summary>A decoder stopped before its process started must not start one that nothing will kill.</summary>
    [Fact]
    public async Task CancelledBeforeStart_LeavesNoProcess()
    {
        if (OperatingSystem.IsWindows()) return;
        var pidFile = Path.Combine(Path.GetTempPath(), $"dsd-{Guid.NewGuid():N}.pid");
        var decoder = new ShellDecoder("exec sleep 30", pidFile);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await decoder.StartAsync(Channel, cts.Token);
        await Task.Delay(300);

        Assert.False(File.Exists(pidFile) && ProcessAlive(File.ReadAllText(pidFile)), "decoder process outlived a cancelled start");
        File.Delete(pidFile);
    }

    /// <summary>Cancelling a running decoder's token, without Stop(), still ends its process.</summary>
    [Fact]
    public async Task CancelledWhileRunning_KillsTheProcess()
    {
        if (OperatingSystem.IsWindows()) return;
        var pidFile = Path.Combine(Path.GetTempPath(), $"dsd-{Guid.NewGuid():N}.pid");
        var decoder = new ShellDecoder("exec sleep 30", pidFile);
        using var cts = new CancellationTokenSource();

        var run = decoder.StartAsync(Channel, cts.Token);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!File.Exists(pidFile) || File.ReadAllText(pidFile).Trim() == "")
        {
            Assert.True(DateTime.UtcNow < deadline, "decoder never started");
            await Task.Delay(20);
        }
        var pid = File.ReadAllText(pidFile);
        cts.Cancel();
        await run;
        await Task.Delay(300);

        Assert.False(ProcessAlive(pid), "decoder process outlived its cancelled run");
        File.Delete(pidFile);
    }

    private static bool ProcessAlive(string pid) =>
        int.TryParse(pid.Trim(), out var id) && Directory.Exists($"/proc/{id}") &&
        !File.ReadAllText($"/proc/{id}/stat").Split(' ')[2].Equals("Z");

    /// <summary>A decoder that exits by itself is started again, backing off while it keeps failing.</summary>
    [Fact]
    public async Task Runner_RestartsADecoderThatExits()
    {
        var time = new FakeTimeProvider();
        var decoder = new Mock<IDecoder>();
        var starts = 0;
        decoder.Setup(d => d.StartAsync(It.IsAny<Channel>(), It.IsAny<CancellationToken>()))
               .Returns(() => { Interlocked.Increment(ref starts); return Task.CompletedTask; });
        using var cts = new CancellationTokenSource();

        var run = DecoderRunner.RunAsync(decoder.Object, Channel, NullLogger.Instance, cts.Token, time);
        await WaitFor(() => starts == 1);
        time.Advance(DecoderRunner.FirstRetry);
        await WaitFor(() => starts == 2);
        time.Advance(DecoderRunner.FirstRetry); // the second retry waits twice as long
        await Task.Delay(100);
        Assert.Equal(2, starts);
        time.Advance(DecoderRunner.FirstRetry);
        await WaitFor(() => starts == 3);

        cts.Cancel();
        await run;
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "condition not met");
            await Task.Delay(10);
        }
    }
}
