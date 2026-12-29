using Microsoft.Data.Sqlite;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using OpenScanner.Server.Models;
using OpenScanner.Server.Interfaces;

namespace OpenScanner.Server.Services;

/// <summary>
/// Custom ILogger implementation that stores logs in memory for diagnostic purposes.
/// </summary>
public class MemoryLogger : ILogger
{
    private readonly string _categoryName;
    private readonly ConcurrentQueue<string> _logs;

    public MemoryLogger(string categoryName, ConcurrentQueue<string> logs)
    {
        _categoryName = categoryName;
        _logs = logs;
    }

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        var message = $"{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} [{logLevel}] [{_categoryName}] {formatter(state, exception)}";
        if (exception != null)
        {
            message += Environment.NewLine + exception.ToString();
        }

        _logs.Enqueue(message);

        // Keep last 1000 lines
        while (_logs.Count > 1000)
        {
            _logs.TryDequeue(out _);
        }
    }
}

/// <summary>
/// Logger provider that creates instances of <see cref="MemoryLogger"/>.
/// </summary>
public class MemoryLoggerProvider : ILoggerProvider
{
    private readonly ConcurrentQueue<string> _logs = new();

    public ILogger CreateLogger(string categoryName) => new MemoryLogger(categoryName, _logs);

    public void Dispose() { }

    /// <summary>
    /// Retrieves all logs currently stored in memory.
    /// </summary>
    public IEnumerable<string> GetLogs() => _logs.ToArray();
}

/// <summary>
/// Service responsible for gathering system diagnostics and creating support packages.
/// </summary>
public class SupportService : ISupportService
{
    private readonly IConfiguration _configuration;
    private readonly MemoryLoggerProvider _loggerProvider;
    private readonly IDatabase _db;
    private readonly IRadioSource _radio;
    private readonly GpsService _gps;
    private readonly ITranscriptionService _transcription;
    private readonly WebSocketBroadcaster _broadcaster;
    private readonly IRecordingService _recording;
    private readonly RecordingCleanupService _cleanup;

    // Previous CPU samples, retained so a percentage can be computed from the
    // delta between successive polls (this service is a singleton).
    private readonly object _cpuLock = new();
    private (long Idle, long Total)? _lastProcStat;
    private (DateTime When, TimeSpan Cpu)? _lastProcessCpu;

    // systemd units the debug page reports on, in display order.
    private static readonly string[] MonitoredUnits = { "openscanner", "gpsd" };

    /// <summary>
    /// Initializes a new instance of the <see cref="SupportService"/> class.
    /// </summary>
    public SupportService(IConfiguration configuration, ILoggerProvider loggerProvider, IDatabase db, IRadioSource radio, GpsService gps, ITranscriptionService transcription, WebSocketBroadcaster broadcaster, IRecordingService recording, RecordingCleanupService cleanup)
    {
        _configuration = configuration;
        _loggerProvider = (MemoryLoggerProvider)loggerProvider;
        _db = db;
        _radio = radio;
        _gps = gps;
        _transcription = transcription;
        _broadcaster = broadcaster;
        _recording = recording;
        _cleanup = cleanup;
    }

    /// <inheritdoc />
    public Dictionary<string, string> GetVersionInfo()
    {
        var info = new Dictionary<string, string>();
        
        try
        {
            var assembly = Assembly.GetExecutingAssembly();
            var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            
            if (!string.IsNullOrEmpty(version))
            {
                var plusIndex = version.IndexOf('+');
                if (plusIndex >= 0)
                {
                    info["Commit"] = version.Substring(plusIndex + 1);
                    info["Version"] = version.Substring(0, plusIndex);
                }
                else
                {
                    info["Version"] = version;
                    info["Commit"] = "Unknown";
                }
            }
        }
        catch (Exception ex)
        {
            _loggerProvider.CreateLogger(nameof(SupportService)).LogDebug(ex, "Failed to get version info");
        }

        if (!info.ContainsKey("Commit") || info["Commit"] == "Unknown")
        {
            // Try to read from git directly if we are in a dev environment
            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo("git", "rev-parse HEAD")
                {
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using var process = System.Diagnostics.Process.Start(psi);
                if (process != null)
                {
                    var output = process.StandardOutput.ReadToEnd().Trim();
                    process.WaitForExit();
                    if (process.ExitCode == 0 && !string.IsNullOrEmpty(output))
                    {
                        info["Commit"] = output;
                    }
                }
            }
            catch { }
        }

        info["CpuCores"] = Environment.ProcessorCount.ToString();
        return info;
    }

    /// <inheritdoc />
    public SystemStats GetSystemStats()
    {
        var cpu = GetCpuPercent();
        var (usedBytes, totalBytes) = GetMemoryBytes();
        var memPct = totalBytes > 0 ? (double)usedBytes / totalBytes * 100.0 : 0;
        var temp = GetCpuTempCelsius();

        return new SystemStats(
            Math.Round(cpu, 1),
            Math.Round(memPct, 1),
            usedBytes / 1024 / 1024,
            totalBytes / 1024 / 1024,
            _transcription.GetQueueStatus(),
            temp.HasValue ? Math.Round(temp.Value, 1) : (double?)null);
    }

    /// <inheritdoc />
    public async Task<DiagnosticsSnapshot> GetDiagnosticsAsync()
    {
        var state = _radio.GetState();
        var scanner = new ScannerSummary(
            state.Status,
            state.IsHardwareConnected,
            state.CurrentFrequency,
            state.CurrentSignalDb,
            state.SignalStrength,
            state.Gain,
            state.Squelch,
            state.IsAudioStreaming);

        var gps = new GpsDiagnostics(
            _gps.IsGpsdConnected,
            _gps.SecondsSinceLastFix.HasValue ? Math.Round(_gps.SecondsSinceLastFix.Value, 1) : null,
            _gps.LastKnownLocation);

        DbStats dbStats;
        try
        {
            dbStats = await _db.GetDbStatsAsync();
        }
        catch (Exception ex)
        {
            _loggerProvider.CreateLogger(nameof(SupportService)).LogDebug(ex, "Failed to read DB stats");
            dbStats = new DbStats(0, 0, 0, null, null);
        }

        var connections = new ConnectionStats(_broadcaster.ControlClientCount, _broadcaster.AudioClientCount);
        var recording = new RecordingActivity(_recording.ActiveRecordingCount, _recording.ActiveRecordingIds.ToList());
        var cleanup = new CleanupStatus(
            _cleanup.LastRunUtc?.ToString("o"),
            _cleanup.LastFreeBytes,
            _cleanup.TotalPurged);

        string? modelStatus = null;
        try { modelStatus = await _db.GetSettingAsync("TranscriptionModelStatus"); }
        catch (Exception ex) { _loggerProvider.CreateLogger(nameof(SupportService)).LogDebug(ex, "Failed to read model status"); }

        return new DiagnosticsSnapshot(
            GetUptime(),
            scanner,
            gps,
            dbStats,
            connections,
            recording,
            _radio.GetDiagnostics(),
            cleanup,
            modelStatus);
    }

    // System-wide CPU utilisation (0-100). Uses /proc/stat deltas on Linux and
    // falls back to this process's CPU time on other platforms (dev/macOS).
    private double GetCpuPercent()
    {
        lock (_cpuLock)
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux) && File.Exists("/proc/stat"))
            {
                try
                {
                    var first = File.ReadLines("/proc/stat").FirstOrDefault();
                    if (first != null && first.StartsWith("cpu "))
                    {
                        var parts = first.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        // parts[0]="cpu"; then user nice system idle iowait irq softirq steal ...
                        var values = parts.Skip(1).Select(p => long.TryParse(p, out var v) ? v : 0).ToArray();
                        long idle = values.Length > 3 ? values[3] + (values.Length > 4 ? values[4] : 0) : 0; // idle + iowait
                        long total = values.Sum();

                        double pct = 0;
                        if (_lastProcStat is { } prev && total > prev.Total)
                        {
                            var dTotal = total - prev.Total;
                            var dIdle = idle - prev.Idle;
                            pct = (1.0 - (double)dIdle / dTotal) * 100.0;
                        }
                        _lastProcStat = (idle, total);
                        return Math.Clamp(pct, 0, 100);
                    }
                }
                catch (Exception ex)
                {
                    _loggerProvider.CreateLogger(nameof(SupportService)).LogDebug(ex, "Failed to read /proc/stat");
                }
            }

            // Cross-platform fallback: this process's CPU usage across all cores.
            try
            {
                using var proc = Process.GetCurrentProcess();
                var now = DateTime.UtcNow;
                var cpu = proc.TotalProcessorTime;
                double pct = 0;
                if (_lastProcessCpu is { } prev)
                {
                    var wallMs = (now - prev.When).TotalMilliseconds;
                    var cpuMs = (cpu - prev.Cpu).TotalMilliseconds;
                    if (wallMs > 0)
                        pct = cpuMs / (wallMs * Environment.ProcessorCount) * 100.0;
                }
                _lastProcessCpu = (now, cpu);
                return Math.Clamp(pct, 0, 100);
            }
            catch (Exception ex)
            {
                _loggerProvider.CreateLogger(nameof(SupportService)).LogDebug(ex, "Failed to compute process CPU");
                return 0;
            }
        }
    }

    // Returns (usedBytes, totalBytes) of physical memory. Uses /proc/meminfo on
    // Linux; elsewhere reports the managed heap against total available memory.
    private (long Used, long Total) GetMemoryBytes()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux) && File.Exists("/proc/meminfo"))
        {
            try
            {
                long total = 0, available = 0;
                foreach (var line in File.ReadLines("/proc/meminfo"))
                {
                    if (line.StartsWith("MemTotal:")) total = ParseMeminfoKb(line);
                    else if (line.StartsWith("MemAvailable:")) available = ParseMeminfoKb(line);
                    if (total > 0 && available > 0) break;
                }
                if (total > 0)
                    return ((total - available) * 1024, total * 1024);
            }
            catch (Exception ex)
            {
                _loggerProvider.CreateLogger(nameof(SupportService)).LogDebug(ex, "Failed to read /proc/meminfo");
            }
        }

        try
        {
            var totalAvail = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
            using var proc = Process.GetCurrentProcess();
            var used = proc.WorkingSet64;
            if (totalAvail <= 0) totalAvail = used;
            return (used, totalAvail);
        }
        catch (Exception ex)
        {
            _loggerProvider.CreateLogger(nameof(SupportService)).LogDebug(ex, "Failed to read process memory");
            return (0, 0);
        }
    }

    // CPU/SoC temperature in °C, or null when no sensor is available. Reads the
    // Linux thermal sysfs first (covers Raspberry Pi and x86 boards), then falls
    // back to best-effort shell commands for boards/OSes that don't expose sysfs.
    private double? GetCpuTempCelsius()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
        {
            try
            {
                double? best = null;
                double? preferred = null;
                foreach (var zone in Directory.EnumerateDirectories("/sys/class/thermal", "thermal_zone*"))
                {
                    var tempPath = Path.Combine(zone, "temp");
                    if (!File.Exists(tempPath)) continue;
                    if (!long.TryParse(File.ReadAllText(tempPath).Trim(), out var milli)) continue;
                    var celsius = milli / 1000.0;
                    if (celsius <= 0 || celsius > 200) continue; // ignore obviously bogus readings

                    best = best is { } b ? Math.Max(b, celsius) : celsius;

                    var typePath = Path.Combine(zone, "type");
                    if (preferred is null && File.Exists(typePath))
                    {
                        var type = File.ReadAllText(typePath).Trim().ToLowerInvariant();
                        if (type.Contains("cpu") || type.Contains("x86_pkg") || type.Contains("soc"))
                            preferred = celsius;
                    }
                }
                if (preferred is { } p) return p;
                if (best is { } m) return m;
            }
            catch (Exception ex)
            {
                _loggerProvider.CreateLogger(nameof(SupportService)).LogDebug(ex, "Failed to read thermal sysfs");
            }

            // Raspberry Pi boards without a usable thermal zone expose vcgencmd.
            var vc = ParseTempOutput(RunCommand("vcgencmd", new[] { "measure_temp" }, 1500));
            if (vc.HasValue) return vc;
        }
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            // Optional Homebrew tool; fails cleanly (returns null) when not installed.
            var osx = ParseTempOutput(RunCommand("osx-cpu-temp", Array.Empty<string>(), 1500));
            if (osx.HasValue) return osx;
        }

        return null;
    }

    // Extracts the first temperature number from strings like "temp=54.3'C" or "55.2°C".
    private static double? ParseTempOutput(string? output)
    {
        if (string.IsNullOrWhiteSpace(output)) return null;
        var match = System.Text.RegularExpressions.Regex.Match(output, @"-?\d+(?:\.\d+)?");
        if (match.Success && double.TryParse(match.Value, System.Globalization.CultureInfo.InvariantCulture, out var v)
            && v > 0 && v <= 200)
            return v;
        return null;
    }

    // "MemTotal:       8123456 kB" -> 8123456
    private static long ParseMeminfoKb(string line)
    {
        var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 && long.TryParse(parts[1], out var kb) ? kb : 0;
    }

    /// <inheritdoc />
    public ServicesSnapshot GetServices()
    {
        return new ServicesSnapshot(GetServiceStatuses(), GetListeningPorts());
    }

    private List<ServiceStatus> GetServiceStatuses()
    {
        var result = new List<ServiceStatus>();

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
        {
            foreach (var unit in MonitoredUnits)
            {
                var output = RunCommand("systemctl", new[] { "show", unit, "-p", "ActiveState", "-p", "SubState", "-p", "MainPID", "-p", "Description" }, 4000);
                if (output == null)
                {
                    // systemctl missing entirely: stop probing further units.
                    break;
                }

                var props = ParseKeyValues(output);
                var active = props.GetValueOrDefault("ActiveState", "unknown");
                var sub = props.GetValueOrDefault("SubState", "");
                var pid = props.GetValueOrDefault("MainPID", "0");
                var desc = props.GetValueOrDefault("Description", unit);

                // A never-installed unit shows LoadState=not-found / ActiveState=inactive.
                var detail = pid != "0" && !string.IsNullOrEmpty(pid)
                    ? $"{desc} (pid {pid})"
                    : desc;
                result.Add(new ServiceStatus(unit, string.IsNullOrEmpty(sub) ? active : $"{active} ({sub})", detail));
            }
        }

        if (result.Count == 0)
        {
            // No systemd (e.g. macOS dev): report the app itself as the running service.
            using var self = Process.GetCurrentProcess();
            result.Add(new ServiceStatus("openscanner", "active (running)", $"OpenScanner Server (pid {self.Id})"));
        }

        return result;
    }

    private List<ListeningPort> GetListeningPorts()
    {
        var ports = new List<ListeningPort>();

        // Prefer `ss` on Linux; fall back to `lsof` (available on macOS/dev).
        var ss = RuntimeInformation.IsOSPlatform(OSPlatform.Linux)
            ? RunCommand("ss", new[] { "-H", "-ltnp" }, 4000)
            : null;

        if (ss != null)
        {
            foreach (var line in ss.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var cols = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                // State Recv-Q Send-Q Local:Port Peer:Port [users:(("proc",pid=..))]
                if (cols.Length < 4) continue;
                var port = ExtractPort(cols[3]);
                if (port <= 0) continue;
                var proc = cols.Length >= 6 ? ExtractSsProcess(cols[5]) : "";
                ports.Add(new ListeningPort("tcp", port, proc));
            }
        }
        else
        {
            var lsof = RunCommand("lsof", new[] { "-nP", "-iTCP", "-sTCP:LISTEN" }, 4000);
            if (lsof != null)
            {
                foreach (var line in lsof.Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1))
                {
                    var cols = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (cols.Length < 9) continue;
                    var port = ExtractPort(cols[8]); // NAME column, e.g. *:8080
                    if (port <= 0) continue;
                    ports.Add(new ListeningPort("tcp", port, cols[0]));
                }
            }
        }

        // Distinct by port, sorted for a stable display.
        return ports
            .GroupBy(p => p.Port)
            .Select(g => g.First())
            .OrderBy(p => p.Port)
            .ToList();
    }

    // Pull the trailing port out of an address token like "0.0.0.0:80", "[::]:443", "*:8080".
    private static int ExtractPort(string addr)
    {
        var idx = addr.LastIndexOf(':');
        if (idx < 0 || idx == addr.Length - 1) return -1;
        return int.TryParse(addr[(idx + 1)..], out var port) ? port : -1;
    }

    // users:(("dotnet",pid=1234,fd=200)) -> "dotnet"
    private static string ExtractSsProcess(string users)
    {
        var start = users.IndexOf("((\"", StringComparison.Ordinal);
        if (start < 0) return "";
        start += 3;
        var end = users.IndexOf('"', start);
        return end > start ? users[start..end] : "";
    }

    private static Dictionary<string, string> ParseKeyValues(string output)
    {
        var dict = new Dictionary<string, string>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = line.IndexOf('=');
            if (eq > 0) dict[line[..eq]] = line[(eq + 1)..].Trim();
        }
        return dict;
    }

    /// <inheritdoc />
    public async Task<string> GetSystemdLogsAsync(int lines)
    {
        lines = Math.Clamp(lines, 1, 5000);

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
        {
            var output = await RunCommandAsync("journalctl", new[] { "-u", "openscanner", "-n", lines.ToString(), "--no-pager", "-o", "short-iso" }, 8000);
            if (!string.IsNullOrWhiteSpace(output))
                return output;
        }

        // Fallback (macOS dev, or journalctl unavailable): in-memory log buffer.
        var buffered = _loggerProvider.GetLogs().ToArray();
        var tail = buffered.Length > lines ? buffered[^lines..] : buffered;
        return string.Join(Environment.NewLine, tail);
    }

    // Runs a command and returns stdout, or null if the executable is missing /
    // fails to start. Non-zero exit codes still return whatever stdout was produced.
    private string? RunCommand(string fileName, string[] args, int timeoutMs)
    {
        return RunCommandAsync(fileName, args, timeoutMs).GetAwaiter().GetResult();
    }

    private async Task<string?> RunCommandAsync(string fileName, string[] args, int timeoutMs)
    {
        try
        {
            var psi = new ProcessStartInfo(fileName)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (var a in args) psi.ArgumentList.Add(a);

            using var proc = Process.Start(psi);
            if (proc == null) return null;

            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            _ = proc.StandardError.ReadToEndAsync();

            using var cts = new CancellationTokenSource(timeoutMs);
            try
            {
                await proc.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                try { proc.Kill(true); } catch { }
                return null;
            }

            return await stdoutTask;
        }
        catch (Exception ex)
        {
            _loggerProvider.CreateLogger(nameof(SupportService)).LogDebug(ex, "Command '{Cmd}' failed", fileName);
            return null;
        }
    }

    // Saved settings whose values must not appear in a support package.
    private static readonly string[] PrivateSettings =
        { "NtfyToken", "NtfyTopic", "NtfyServerUrl", "NtfyClickUrl", "RemoteTranscriptionUrl", "PowerDmsDepartment" };

    // The only configuration included in a support package. The full configuration also holds every
    // environment variable.
    private static readonly string[] SharedConfigKeys =
    {
        "Logging:LogLevel:Default", "Radio:Provider", "Radio:SkipDuration", "Recording:MinFreeDiskBytes",
        "Transcription:Model", "Transcription:BeamSize", "Transcription:WhisperThreads",
        "Transcription:TimeoutSeconds", "Transcription:RemoteTimeoutSeconds", "Transcription:AudioFilters",
    };

    /// <summary>
    /// Creates a ZIP archive containing diagnostic information. People attach it to public issues, so
    /// it lists what to include field by field and must not hold transcripts, locations, network
    /// addresses, keys or saved settings.
    /// </summary>
    /// <param name="update">The updater's status, to include.</param>
    /// <returns>Byte array of the ZIP file.</returns>
    public async Task<byte[]> CreateSupportPackageAsync(UpdateStatus? update = null)
    {
        // Not caught: without these values the log can't be cleaned, so there is no package.
        var privateValues = new List<string?>();
        foreach (var key in PrivateSettings) privateValues.Add(await _db.GetSettingAsync(key));
        privateValues.AddRange(AiServerPool.ParseExtraServers(await _db.GetSettingAsync(AiServerPool.ExtraServersSetting)));
        privateValues.Add(_configuration["PowerDMS:Department"]);
        var state = _radio.GetState();
        var sdrs = state.Devices ?? Array.Empty<SdrDeviceState>();
        privateValues.AddRange(sdrs.Select(d => d.Serial).Where(s => s is { Length: >= 4 }));
        var scrubber = new SupportLogScrubber(privateValues, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            var logEntry = archive.CreateEntry("application.log");
            using (var writer = new StreamWriter(logEntry.Open()))
            {
                foreach (var line in _loggerProvider.GetLogs())
                {
                    await writer.WriteLineAsync(scrubber.Scrub(line));
                }
            }

            using (var writer = new StreamWriter(archive.CreateEntry("service_problems.log").Open()))
            {
                foreach (var entry in await GetServiceProblemsAsync())
                {
                    await writer.WriteLineAsync(scrubber.Scrub(entry));
                }
            }

            await WriteJsonAsync(archive, "system_info.json", new
            {
                Timestamp = DateTime.UtcNow,
                Version = GetVersionInfo(),
                OS = RuntimeInformation.OSDescription,
                Architecture = RuntimeInformation.OSArchitecture.ToString(),
                Framework = RuntimeInformation.FrameworkDescription,
                Uptime = GetUptime(),
                CpuLoad = GetCpuLoad(),
                MemoryUsage = GetMemoryUsage(),
                Hardware = GetHardwareHealth(),
                Scanner = new
                {
                    state.Status,
                    state.IsHardwareConnected,
                    state.CurrentFrequency,
                    state.CurrentSignalDb,
                    state.SignalStrength,
                    state.Gain,
                    state.Squelch,
                    state.Ppm,
                    state.IsAudioStreaming,
                },
                Radio = _radio.GetDiagnostics(),
                Gps = new { _gps.IsGpsdConnected, HasFix = _gps.GetLastLocation() != null },
                DiskSpace = GetDiskSpaceInfo(),
            });

            await WriteJsonAsync(archive, "radio.json", new
            {
                // Numbered, because their IDs contain serial numbers.
                Sdrs = sdrs.Select((d, i) => new
                {
                    Number = i + 1, d.Product, d.Attached, d.Enabled, d.Role, d.Status, d.IsHardwareConnected,
                    d.GainClass, d.Gain, d.CenterFrequency, d.CurrentFrequency, d.Frequencies,
                }),
                Channels = await GetChannelSettingsAsync(sdrs),
            });

            await WriteJsonAsync(archive, "transcription.json", await GetTranscriptionSummaryAsync(scrubber));

            if (update != null)
            {
                await WriteJsonAsync(archive, "update.json", new
                {
                    update.State, update.Phase, update.Channel, update.LatestTag,
                    update.UpdateAvailable, update.LastCheckedUtc,
                    Error = update.Error is { } error ? scrubber.Scrub(error) : null,
                    Log = update.Log.Select(scrubber.Scrub),
                });
            }

            await WriteJsonAsync(archive, "database_summary.json", await GetDatabaseSummaryAsync());

            await WriteJsonAsync(archive, "config_summary.json", SharedConfigKeys
                .Select(key => (Key: key, Value: _configuration[key]))
                .Where(c => !string.IsNullOrEmpty(c.Value))
                .ToDictionary(c => c.Key, c => c.Value));
        }

        return ms.ToArray();
    }

    private static async Task WriteJsonAsync(ZipArchive archive, string name, object value)
    {
        using var writer = new StreamWriter(archive.CreateEntry(name).Open());
        await writer.WriteAsync(JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));
    }

    // Problems from the systemd journal. The in-memory log starts empty after a crash or restart, and
    // routine messages push older problems out of it.
    private async Task<List<string>> GetServiceProblemsAsync()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux)) return new List<string> { "Not available: no systemd journal." };

        using var self = Process.GetCurrentProcess();
        var started = $"@{new DateTimeOffset(self.StartTime).ToUnixTimeSeconds()}";
        // OpenScanner can also run as a user service.
        foreach (var scope in new[] { Array.Empty<string>(), new[] { "--user" } })
        {
            // Read separately, so a long run since the restart doesn't hide what led up to it.
            var before = SupportJournal.ExtractProblems(await ReadJournalAsync(scope, "--until", started), 300);
            var since = SupportJournal.ExtractProblems(await ReadJournalAsync(scope, "--since", started), 300);
            if (before.Count + since.Count == 0) continue;
            return before.Prepend("=== Before the last start ===").Append("=== Since the last start ===").Concat(since).ToList();
        }
        return new List<string> { "No problems found in the systemd journal, or it can't be read." };
    }

    private Task<string?> ReadJournalAsync(string[] scope, string bound, string time) =>
        RunCommandAsync("journalctl", scope.Concat(new[]
        {
            "-u", "openscanner", bound, time, "-n", "20000", "--no-pager", "-o", "json",
            "--output-fields=MESSAGE,SYSLOG_IDENTIFIER",
        }).ToArray(), 15000);

    private object GetHardwareHealth()
    {
        string? model = null;
        foreach (var path in new[] { "/proc/device-tree/model", "/sys/class/dmi/id/product_name" })
        {
            try
            {
                if (model == null && File.Exists(path)) model = File.ReadAllText(path).Trim('\0', ' ', '\n');
            }
            catch (Exception ex)
            {
                _loggerProvider.CreateLogger(nameof(SupportService)).LogDebug(ex, "Failed to read the hardware model");
            }
        }
        return new
        {
            Model = model,
            TempCelsius = GetCpuTempCelsius(),
            // Null when this isn't a Raspberry Pi.
            PiPower = model?.StartsWith("Raspberry Pi", StringComparison.Ordinal) == true
                ? ParseThrottled(RunCommand("vcgencmd", new[] { "get_throttled" }, 1500))
                : null,
        };
    }

    /// <summary>
    /// Reads "throttled=0x50005" from vcgencmd. The low bits are happening now; the same bits
    /// shifted by 16 have happened since boot.
    /// </summary>
    internal static Dictionary<string, bool>? ParseThrottled(string? output)
    {
        var match = System.Text.RegularExpressions.Regex.Match(output ?? "", "throttled=0x([0-9a-fA-F]{1,8})");
        if (!match.Success) return null;
        var bits = Convert.ToUInt32(match.Groups[1].Value, 16);
        return new Dictionary<string, bool>
        {
            ["LowVoltageNow"] = (bits & 0x1) != 0,
            ["ThrottledNow"] = (bits & 0x4) != 0,
            ["LowVoltageSinceBoot"] = (bits & 0x10000) != 0,
            ["ThrottledSinceBoot"] = (bits & 0x40000) != 0,
        };
    }

    // How each channel is tuned and decoded, without its name, place or keys.
    private async Task<object> GetChannelSettingsAsync(SdrDeviceState[] sdrs)
    {
        try
        {
            return (await _db.GetAllChannelsAsync()).Select(c =>
            {
                var sdr = c.SdrDeviceId == null ? -1 : Array.FindIndex(sdrs, d => d.Id == c.SdrDeviceId);
                return new
                {
                    c.Frequency, c.Mode, c.Bandwidth, c.P25Demodulation, c.P25Phase, c.P25Slot,
                    HasP25SystemIds = c.P25Wacn != null, c.P25Trunking, HasP25Talkgroups = c.P25Talkgroups != null, c.DmrSlot, c.DmrColorCode, c.DmrTalkgroup, c.Avoid,
                    PinnedToSdr = sdr < 0 ? (int?)null : sdr + 1,
                };
            }).ToList();
        }
        catch (Exception ex)
        {
            return SummaryError(ex, "channels");
        }
    }

    private async Task<object> GetTranscriptionSummaryAsync(SupportLogScrubber scrubber)
    {
        try
        {
            var settings = new Dictionary<string, string?>();
            foreach (var key in new[]
            {
                "EnableTranscription", "TranscriptionBackend", "TranscriptionModel", "TranscriptionModelStatus",
                "RemoteTranscriptionModel", "TranscriptionThreads", "TranscriptionTimeoutSeconds", "RemoteTranscriptionTimeoutSeconds", "AiFeaturesEnabled",
            })
            {
                settings[key] = await _db.GetSettingAsync(key) is { } value ? scrubber.Scrub(value) : null;
            }
            return new { Queue = _transcription.GetQueueStatus(), Settings = settings };
        }
        catch (Exception ex)
        {
            return SummaryError(ex, "transcription settings");
        }
    }

    private object SummaryError(Exception ex, string what)
    {
        _loggerProvider.CreateLogger(nameof(SupportService)).LogWarning(ex, "Failed to add the {What} to the support package", what);
        // The type only: the message could hold a path.
        return new { Error = ex is SqliteException sql ? $"SQLite error {sql.SqliteErrorCode}" : ex.GetType().Name };
    }

    private async Task<object> GetDatabaseSummaryAsync()
    {
        try
        {
            var path = GetDatabasePath();
            return new
            {
                SizeBytes = FileSize(path),
                WalSizeBytes = FileSize(path + "-wal"),
                Recordings = await _db.GetDbStatsAsync(),
                Contents = await _db.GetDbSummaryAsync(),
            };
        }
        catch (Exception ex)
        {
            return SummaryError(ex, "database summary");
        }

        static long? FileSize(string path) => File.Exists(path) ? new FileInfo(path).Length : null;
    }

    private string GetDatabasePath()
    {
        return Path.Combine(AppPaths.DataDir, "openscanner.db");
    }

    private static string GetRecordingsPath()
    {
        return AppPaths.RecordingsDir;
    }

    /// <inheritdoc />
    public StorageInfo GetStorageInfo()
    {
        var logger = _loggerProvider.CreateLogger(nameof(SupportService));

        long recordingsBytes = 0;
        int recordingsCount = 0;
        try
        {
            var dir = GetRecordingsPath();
            if (Directory.Exists(dir))
            {
                foreach (var file in Directory.EnumerateFiles(dir))
                {
                    try
                    {
                        recordingsBytes += new FileInfo(file).Length;
                        recordingsCount++;
                    }
                    catch (Exception ex) { logger.LogDebug(ex, "Failed to stat recording {File}", file); }
                }
            }
        }
        catch (Exception ex) { logger.LogDebug(ex, "Failed to size recordings directory"); }

        long databaseBytes = 0;
        try
        {
            var dbPath = GetDatabasePath();
            if (File.Exists(dbPath)) databaseBytes = new FileInfo(dbPath).Length;
        }
        catch (Exception ex) { logger.LogDebug(ex, "Failed to size database"); }

        long diskFree = 0, diskTotal = 0;
        try
        {
            var drive = new DriveInfo(AppPaths.DataDir);
            diskFree = drive.AvailableFreeSpace;
            diskTotal = drive.TotalSize;
        }
        catch (Exception ex) { logger.LogDebug(ex, "Failed to read disk space"); }

        return new StorageInfo(recordingsBytes, recordingsCount, databaseBytes, diskFree, diskTotal);
    }

    private object GetDiskSpaceInfo()
    {
        try
        {
            var drive = new DriveInfo(AppPaths.DataDir);
            return new
            {
                TotalSizeGB = drive.TotalSize / 1024 / 1024 / 1024,
                FreeSpaceGB = drive.AvailableFreeSpace / 1024 / 1024 / 1024
            };
        }
        catch (Exception ex)
        {
            var logger = _loggerProvider.CreateLogger(nameof(SupportService));
            logger.LogDebug(ex, "Failed to get disk space info");
            return "N/A";
        }
    }

    private string GetUptime()
    {
        try
        {
            var uptime = TimeSpan.FromMilliseconds(Environment.TickCount64);
            return uptime.ToString(@"dd\.hh\:mm\:ss");
        }
        catch (Exception ex)
        {
            _loggerProvider.CreateLogger(nameof(SupportService)).LogError(ex, "Failed to get uptime");
            return "Unknown";
        }
    }

    private object GetCpuLoad()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
        {
            try
            {
                if (File.Exists("/proc/loadavg"))
                {
                    return File.ReadAllText("/proc/loadavg").Trim();
                }
            }
            catch (Exception ex)
            {
                _loggerProvider.CreateLogger(nameof(SupportService)).LogError(ex, "Failed to get CPU load");
            }
        }
        return "N/A";
    }

    private object GetMemoryUsage()
    {
        var result = new Dictionary<string, object>();
        var logger = _loggerProvider.CreateLogger(nameof(SupportService));
        
        // Process memory
        try
        {
            using var proc = Process.GetCurrentProcess();
            result["ProcessWorkingSetMB"] = proc.WorkingSet64 / 1024 / 1024;
            result["ProcessPrivateMemoryMB"] = proc.PrivateMemorySize64 / 1024 / 1024;
            result["GCTotalMemoryMB"] = GC.GetTotalMemory(false) / 1024 / 1024;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to get process memory usage");
        }

        // System memory (Linux)
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
        {
            try
            {
                if (File.Exists("/proc/meminfo"))
                {
                    var lines = File.ReadAllLines("/proc/meminfo").Take(5); // MemTotal, MemFree, MemAvailable, Buffers, Cached
                    foreach (var line in lines)
                    {
                        var parts = line.Split(':', StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length == 2)
                        {
                            result[parts[0].Trim()] = parts[1].Trim();
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to get system memory usage (Linux)");
            }
        }

        return result;
    }
}
