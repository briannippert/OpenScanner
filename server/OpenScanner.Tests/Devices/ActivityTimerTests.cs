using OpenScanner.Server.Devices;
using Xunit;

namespace OpenScanner.Tests.Devices;

/// <summary>
/// The activity timer ends a recording after a stretch of silence. It is re-armed from the
/// decoder's audio and metadata threads at the same time; a race there once left stray timers
/// that fired mid-call and split one long P25 transmission into back-to-back ~2s clips.
/// </summary>
public class ActivityTimerTests
{
    [Fact]
    public async Task Fires_once_after_the_last_arm()
    {
        var timer = new ActivityTimer();
        int fired = 0;

        // Wide margins on both sides of each deadline, so a loaded test run (Task.Delay only
        // ever overshoots) can't make this flaky: the first arm's deadline is long past when
        // checked, and the second's is far off.
        timer.Arm(100, () => Interlocked.Increment(ref fired));
        await Task.Delay(50);
        timer.Arm(1500, () => Interlocked.Increment(ref fired));
        await Task.Delay(400);
        Assert.Equal(0, fired); // the first arm was superseded

        await Task.Delay(1600);
        Assert.Equal(1, fired);
        Assert.False(timer.IsArmed);
    }

    [Fact]
    public async Task Cancel_prevents_firing()
    {
        var timer = new ActivityTimer();
        int fired = 0;

        timer.Arm(50, () => Interlocked.Increment(ref fired));
        timer.Cancel();
        await Task.Delay(200);

        Assert.Equal(0, fired);
        Assert.False(timer.IsArmed);
    }

    [Fact]
    public async Task Concurrent_arms_never_fire_while_activity_continues()
    {
        // Several threads re-arm a short timer far more often than it expires, like the audio
        // and metadata readers during a long call. No arm may leak a timer that fires early.
        var timer = new ActivityTimer();
        int fired = 0;
        const int delayMs = 150;
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(1500));

        var armers = Enumerable.Range(0, 4).Select(_ => Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                timer.Arm(delayMs, () => Interlocked.Increment(ref fired));
                await Task.Delay(Random.Shared.Next(0, 10));
            }
        })).ToArray();
        await Task.WhenAll(armers);

        Assert.Equal(0, fired);

        await Task.Delay(delayMs * 4);
        Assert.Equal(1, fired);
    }
}
