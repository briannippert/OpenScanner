using System.Diagnostics;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;

namespace OpenScanner.Server.Services;

/// <summary>
/// Reboots the host with <c>systemctl reboot</c>. Only a release install on a systemd Linux
/// host may reboot: a source checkout is a developer's own machine, which a button in the
/// web UI must never take down. The installed unit runs as root, so no extra privilege is
/// needed.
/// </summary>
public class HostPowerService : IHostPowerService
{
    /// <summary>How long to wait before rebooting, so the reply gets out first.</summary>
    public static readonly TimeSpan DefaultRebootDelay = TimeSpan.FromSeconds(2);

    private readonly ILogger<HostPowerService> _logger;
    private readonly Func<string?> _unsupportedReason;
    private readonly Func<Task<int>> _reboot;
    private readonly TimeSpan _delay;
    private int _pending;

    public HostPowerService(ILogger<HostPowerService> logger)
        : this(logger, DetectUnsupportedReason, RunSystemctlRebootAsync, DefaultRebootDelay)
    {
    }

    /// <summary>For tests: injects the support check, the reboot command and the delay.</summary>
    /// <param name="logger">Logger.</param>
    /// <param name="unsupportedReason">Returns why rebooting is unavailable, or null when it is.</param>
    /// <param name="reboot">Issues the reboot and returns its exit code.</param>
    /// <param name="delay">Wait before issuing the reboot.</param>
    internal HostPowerService(
        ILogger<HostPowerService> logger,
        Func<string?> unsupportedReason,
        Func<Task<int>> reboot,
        TimeSpan delay)
    {
        _logger = logger;
        _unsupportedReason = unsupportedReason;
        _reboot = reboot;
        _delay = delay;
    }

    /// <inheritdoc />
    public HostPowerStatus GetStatus()
    {
        var reason = _unsupportedReason();
        return new HostPowerStatus
        {
            CanReboot = reason == null,
            Reason = reason,
            RebootPending = Volatile.Read(ref _pending) == 1,
            // Milliseconds since the OS started, so this is the host's uptime.
            UptimeSeconds = Environment.TickCount64 / 1000,
        };
    }

    /// <inheritdoc />
    public bool TryScheduleReboot()
    {
        var reason = _unsupportedReason();
        if (reason != null)
        {
            _logger.LogWarning("Reboot requested but refused: {Reason}", reason);
            return false;
        }
        if (Interlocked.Exchange(ref _pending, 1) == 1) return true;

        _logger.LogWarning("Reboot requested from the web UI; rebooting in {Seconds}s", _delay.TotalSeconds);
        _ = Task.Run(RebootAsync);
        return true;
    }

    private async Task RebootAsync()
    {
        try
        {
            await Task.Delay(_delay);
            var exit = await _reboot();
            if (exit == 0) return;
            _logger.LogError("systemctl reboot exited with code {ExitCode}; the host was not rebooted", exit);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not reboot the host");
        }
        // Failed: let the UI offer the button again.
        Volatile.Write(ref _pending, 0);
    }

    private static string? DetectUnsupportedReason()
    {
        if (AppPaths.IsDesktop)
            return "Rebooting the computer isn't available in the desktop app.";
        if (!AppPaths.IsInstalled)
            return "This server is running from a source checkout, not a release install.";
        // /run/systemd/system exists exactly when systemd is the init system (sd_booted).
        if (!OperatingSystem.IsLinux() || !Directory.Exists("/run/systemd/system"))
            return "Rebooting is only supported on Linux installs managed by systemd.";
        return null;
    }

    private static async Task<int> RunSystemctlRebootAsync()
    {
        var psi = new ProcessStartInfo("systemctl", "reboot")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("Could not start systemctl");
        await proc.WaitForExitAsync();
        return proc.ExitCode;
    }
}
