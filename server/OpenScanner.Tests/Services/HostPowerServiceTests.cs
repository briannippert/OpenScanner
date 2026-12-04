using Microsoft.Extensions.Logging.Abstractions;
using OpenScanner.Server.Services;
using Xunit;

namespace OpenScanner.Tests.Services;

// Shares OPENSCANNER_HOME with AppPathsTests, so it must not run beside them.
[Collection(nameof(AppPathsCollection))]
public class HostPowerServiceTests
{
    private static HostPowerService Create(string? unsupportedReason, Func<Task<int>> reboot) =>
        new(NullLogger<HostPowerService>.Instance, () => unsupportedReason, reboot, TimeSpan.Zero);

    [Fact]
    public async Task TryScheduleReboot_RunsTheRebootOnce_WhenSupported()
    {
        var calls = 0;
        var ran = new TaskCompletionSource();
        var service = Create(null, () => { Interlocked.Increment(ref calls); ran.TrySetResult(); return Task.FromResult(0); });

        Assert.True(service.TryScheduleReboot());
        Assert.True(service.TryScheduleReboot()); // already pending: no second reboot
        await ran.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, calls);
        Assert.True(service.GetStatus().RebootPending);
    }

    [Fact]
    public void GetStatus_ReportsHostUptime()
    {
        var service = Create(null, () => Task.FromResult(0));

        var expected = Environment.TickCount64 / 1000;
        var uptime = service.GetStatus().UptimeSeconds;

        Assert.InRange(uptime, expected - 1, expected + 1);
        Assert.True(uptime > 0);
    }

    [Fact]
    public void TryScheduleReboot_Refuses_WhenUnsupported()
    {
        var calls = 0;
        var service = Create("source checkout", () => { calls++; return Task.FromResult(0); });

        Assert.False(service.TryScheduleReboot());

        var status = service.GetStatus();
        Assert.False(status.CanReboot);
        Assert.Equal("source checkout", status.Reason);
        Assert.False(status.RebootPending);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task FailedReboot_ClearsPending_SoItCanBeRetried()
    {
        var failed = new TaskCompletionSource();
        var service = Create(null, () => { failed.TrySetResult(); return Task.FromResult(1); });

        Assert.True(service.TryScheduleReboot());
        await failed.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // The pending flag is cleared just after the command returns.
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (service.GetStatus().RebootPending && DateTime.UtcNow < deadline) await Task.Delay(10);
        Assert.False(service.GetStatus().RebootPending);
    }

    [Fact]
    public void GetStatus_FromASourceCheckout_CannotReboot()
    {
        var previous = Environment.GetEnvironmentVariable("OPENSCANNER_HOME");
        Environment.SetEnvironmentVariable("OPENSCANNER_HOME", null);
        try
        {
            var status = new HostPowerService(NullLogger<HostPowerService>.Instance).GetStatus();
            Assert.False(status.CanReboot);
            Assert.NotNull(status.Reason);
        }
        finally
        {
            Environment.SetEnvironmentVariable("OPENSCANNER_HOME", previous);
        }
    }
}
