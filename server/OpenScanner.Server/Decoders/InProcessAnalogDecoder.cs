using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Logging;
using OpenScanner.Server.Devices;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;

namespace OpenScanner.Server.Decoders;

/// <summary>
/// Hop-mode analog receiver built on the same DSP as parallel FastScan: rtl_sdr captures
/// 960 kS/s of raw IQ and a single <see cref="ChannelPipeline"/> channelizes, demodulates,
/// filters and squelches it in process.
///
/// <para>This replaced an <c>rtl_fm</c> pipeline that sounded noticeably worse. That pipeline:
/// <list type="bullet">
/// <item>demodulated NFM over a 48 kHz bandwidth, about four times wider than the channel;</item>
/// <item>had no de-emphasis or voice filtering;</item>
/// <item>made up for its low output with 3x gain and hard clipping;</item>
/// <item>squelched at a fixed raw level of 50 that ignored the user's squelch setting and
/// depended on tuner gain. When noise sat above that level it recorded static for as long as
/// it stayed locked on.</item>
/// </list>
/// Running both scan modes through one chain means a fix to one is a fix to both.</para>
/// </summary>
public abstract class InProcessAnalogDecoder : IDecoder
{
    /// <summary>Capture rate: the lowest rtl_sdr rate that decimates evenly to 48 kHz.</summary>
    public const int CaptureRate = 960_000;

    /// <summary>
    /// The dongle is tuned this far below the channel, so the channel sits well clear of the
    /// tuner's DC spike and its 1/f noise at the centre of the capture.
    /// </summary>
    public const double TuneOffsetHz = 150_000;

    private const int OutputRate = 48_000;
    private const int ReadBytes = 16384 * 2;

    private readonly ILogger _logger;
    private readonly object _gate = new();
    private Process? _process;
    private CancellationTokenSource? _cts;
    private ChannelPipeline? _pipeline;
    private double _squelchDb = 10.0;
    private DateTime _monitorUntil = DateTime.MinValue;

    /// <inheritdoc />
    public event Action<byte[]>? OnAudio;

    /// <inheritdoc />
    public event Action<int?, int?, string?>? OnActivity;

    /// <summary>Audio heard only because monitor holds the squelch open; for live listening only.</summary>
    public event Action<byte[]>? OnMonitorAudio;

    /// <inheritdoc />
    public event Action<string>? OnMetadata;

    /// <summary>Never raised: analog voice isn't encrypted.</summary>
    public event Action<string>? OnEncrypted { add { } remove { } }

    /// <summary>Not used: this decoder always captures for itself.</summary>
    public string? InputSource { get; set; }

    /// <inheritdoc />
    public SdrTuning Tuning { get; set; } = new();

    /// <inheritdoc />
    public bool CanFeedInput => false;

    /// <summary>Squelch threshold, in dB of SNR above the noise floor. Applies live.</summary>
    public double SquelchDb
    {
        get => _squelchDb;
        set
        {
            _squelchDb = value;
            lock (_gate) if (_pipeline != null) _pipeline.SquelchDb = value;
        }
    }

    /// <summary>Holds the squelch open (monitor) until the given time. Applies live.</summary>
    public DateTime MonitorUntil
    {
        get => _monitorUntil;
        set
        {
            _monitorUntil = value;
            lock (_gate) if (_pipeline != null) _pipeline.MonitorUntil = value;
        }
    }

    /// <summary>Creates the decoder.</summary>
    protected InProcessAnalogDecoder(ILogger logger)
    {
        _logger = logger;
    }

    /// <summary>The rtl_sdr arguments for a channel: offset-tuned centre, capture rate, tuning.</summary>
    public string GetCaptureArgs(Channel channel)
    {
        double centreMhz = channel.Frequency - TuneOffsetHz / 1e6;
        string centre = centreMhz.ToString("0.######", CultureInfo.InvariantCulture);
        return $"-f {centre}M -s {CaptureRate} {Tuning.CaptureArgs()} -";
    }

    /// <inheritdoc />
    public void FeedInput(byte[] data, int offset, int count) =>
        throw new InvalidOperationException("This decoder captures its own IQ and takes no input.");

    /// <inheritdoc />
    public async Task StartAsync(Channel channel, CancellationToken token)
    {
        Stop();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
        var inner = cts.Token;

        var pipeline = new ChannelPipeline(
            channel, CaptureRate, OutputRate, channel.Frequency - TuneOffsetHz / 1e6,
            decoderFactory: null, _logger, Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance,
            _squelchDb)
        {
            MonitorUntil = _monitorUntil,
        };
        // Pipeline.Start is not called: it would add an MDC1200 decoder, and the hop-mode
        // caller already runs its own over this decoder's audio.
        pipeline.OnAudio += (_, chunk) => OnAudio?.Invoke(chunk);
        pipeline.OnActivity += (_, src, tgt, tone) => OnActivity?.Invoke(src, tgt, tone);
        pipeline.OnMonitorAudio += (_, chunk) => OnMonitorAudio?.Invoke(chunk);

        var args = GetCaptureArgs(channel);
        var psi = new ProcessStartInfo(PlatformTools.RtlSdr, args)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        _logger.LogInformation("Analog decoder starting: {Bin} {Args}", PlatformTools.RtlSdr, args);

        Process? process;
        try
        {
            process = Process.Start(psi);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to start rtl_sdr for analog decoding");
            cts.Dispose();
            return;
        }
        if (process == null) { cts.Dispose(); return; }

        lock (_gate)
        {
            _process = process;
            _cts = cts;
            _pipeline = pipeline;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                string? line;
                while ((line = await process.StandardError.ReadLineAsync(inner)) != null)
                    if (line.Length > 0) OnMetadata?.Invoke(line);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { _logger.LogDebug(ex, "Error reading rtl_sdr stderr"); }
        }, inner);

        try
        {
            await ReadIqAsync(process.StandardOutput.BaseStream, pipeline, inner);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Analog decoder capture failed");
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_process, process)) { _process = null; _pipeline = null; _cts = null; }
            }
            KillQuietly(process);
            process.Dispose();
            pipeline.Dispose();
            cts.Dispose();
        }
    }

    /// <summary>
    /// Feeds IQ to the pipeline until the stream ends. A read can end on an odd byte; that byte
    /// is carried into the next read so I and Q never swap, which would mirror the spectrum.
    /// </summary>
    internal static async Task ReadIqAsync(Stream stream, ChannelPipeline pipeline, CancellationToken token)
    {
        var buffer = new byte[ReadBytes + 1];
        int carried = 0;
        while (!token.IsCancellationRequested)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(carried, ReadBytes), token);
            if (read <= 0) break;

            int total = carried + read;
            int even = total & ~1;
            if (even > 0) pipeline.ProcessIQ(buffer, even);
            carried = total - even;
            if (carried == 1) buffer[0] = buffer[even];
        }
    }

    /// <inheritdoc />
    public void Stop()
    {
        Process? process;
        CancellationTokenSource? cts;
        lock (_gate)
        {
            process = _process;
            cts = _cts;
            _process = null;
            _cts = null;
            _pipeline = null;
        }
        try { cts?.Cancel(); } catch (ObjectDisposedException) { }
        if (process != null) KillQuietly(process);
    }

    private void KillQuietly(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(true);
        }
        catch (Exception ex) { _logger.LogDebug(ex, "Failed to kill rtl_sdr"); }
    }
}
