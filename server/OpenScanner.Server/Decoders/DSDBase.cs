using System.Diagnostics;
using Microsoft.Extensions.Logging;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;

namespace OpenScanner.Server.Decoders;

/// <summary>
/// Base class to simplify invoking DSD-FME
/// </summary>
public abstract class DSDBase : IDecoder
{
    protected readonly ILogger _logger;
    private Process? _decoderProcess;
    private CancellationTokenSource? _decodeCts;

    // Samples for the decoder's stdin, written by one task so a stalled decoder can't block
    // the caller (the SDR read loop, which feeds every parallel channel).
    private System.Threading.Channels.Channel<byte[]>? _input;

    /// <summary>About 0.7 s of 48 kHz discriminator audio in typical channelizer chunks.</summary>
    private const int InputQueueChunks = 48;

    public event Action<byte[]>? OnAudio;
    public event Action<int?, int?, string?>? OnActivity;
    public event Action<string>? OnMetadata;

    public string? InputSource { get; set; }

    /// <inheritdoc />
    public SdrTuning Tuning { get; set; } = new();

    /// <inheritdoc />
    public bool CanFeedInput => InputSource != null;

    protected DSDBase(ILogger logger)
    {
        _logger = logger;
    }

    public abstract string GetCommandLine(Channel channel);

    protected virtual Task OnStarted(CancellationToken token) => Task.CompletedTask;

    public async Task StartAsync(Channel channel, CancellationToken token)
    {
        Stop();
        _decodeCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        var innerToken = _decodeCts.Token;

        var cmd = GetCommandLine(channel);
        
        var psi = new ProcessStartInfo("bash", $"-c \"{cmd}\"")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = CanFeedInput,
            UseShellExecute = false
        };

        _logger.LogInformation($"Decoder starting: {cmd}");

        Process? process;
        try
        {
            process = Process.Start(psi);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to start decoder pipeline");
            return;
        }

        if (process == null) return;
        _decoderProcess = process;

        if (CanFeedInput)
        {
            var input = System.Threading.Channels.Channel.CreateBounded<byte[]>(
                new System.Threading.Channels.BoundedChannelOptions(InputQueueChunks)
                {
                    FullMode = System.Threading.Channels.BoundedChannelFullMode.DropOldest,
                    SingleReader = true,
                });
            _input = input;
            _ = Task.Run(() => PumpInputAsync(process, input.Reader, innerToken), innerToken);
        }

        // The streams are captured from the local process, not the field: Stop() may clear the
        // field before these tasks get going.
        _ = Task.Run(async () => await ProcessAudioStream(process.StandardOutput.BaseStream, innerToken), innerToken);
        _ = Task.Run(async () => await ProcessMetadataStream(process.StandardError, innerToken), innerToken);

        await OnStarted(innerToken);

        try
        {
            await process.WaitForExitAsync(innerToken);
        }
        catch (OperationCanceledException)
        {
            // Expected
        }
    }

    /// <summary>Writes queued input to the decoder's stdin until it exits or is stopped.</summary>
    private async Task PumpInputAsync(Process process, System.Threading.Channels.ChannelReader<byte[]> reader, CancellationToken token)
    {
        try
        {
            var stdin = process.StandardInput.BaseStream;
            await foreach (var chunk in reader.ReadAllAsync(token))
            {
                await stdin.WriteAsync(chunk, token);
                await stdin.FlushAsync(token);
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { /* the decoder exited */ }
        catch (ObjectDisposedException) { /* the process was disposed */ }
        catch (InvalidOperationException) { /* the process is gone */ }
    }

    // Software pre-amp for decoded audio. FM decoders (NFM/WFM) override this
    // to 3.0f to compensate for the low output level of rtl_fm analog audio.
    // Digital decoders (P25) and AM (which uses an ffmpeg volume filter) leave
    // this at 1.0f so their already-normalized audio is not over-amplified.
    protected virtual float AudioGain => 1.0f;

    /// <summary>
    /// Reads s16le PCM from the decoder, applies <see cref="AudioGain"/>, and raises
    /// <see cref="OnAudio"/> with each read's whole samples.
    ///
    /// A pipe read can end mid-sample. That byte is carried into the next read; the old code
    /// passed it through and then treated the next read's first byte as the start of a
    /// sample, so with gain applied every sample after it came out as loud static. Audio is
    /// also raised as soon as it is read. It used to be held until 4 KB or 40 ms had built up,
    /// checked only when the next read arrived, so the last few tens of milliseconds of a
    /// transmission sat in the buffer until the next one started.
    /// </summary>
    private async Task ProcessAudioStream(Stream stream, CancellationToken token)
    {
        var readBuffer = new byte[4096 + 1];
        int carried = 0;
        bool hadData = false;
        float gain = AudioGain;

        try
        {
            while (!token.IsCancellationRequested)
            {
                int read = await stream.ReadAsync(readBuffer.AsMemory(carried, 4096), token);
                if (read == 0) break;

                if (!hadData) { _logger.LogInformation("Decoder: Received first audio bytes"); hadData = true; }

                int total = carried + read;
                int even = total & ~1;
                if (even > 0)
                {
                    var chunk = new byte[even];
                    if (gain == 1.0f)
                    {
                        Buffer.BlockCopy(readBuffer, 0, chunk, 0, even);
                    }
                    else
                    {
                        // Software gain on whole s16le samples, with clipping.
                        for (int i = 0; i < even; i += 2)
                        {
                            short sample = (short)(readBuffer[i] | (readBuffer[i + 1] << 8));
                            int amplified = Math.Clamp((int)(sample * gain), short.MinValue, short.MaxValue);
                            chunk[i] = (byte)(amplified & 0xFF);
                            chunk[i + 1] = (byte)((amplified >> 8) & 0xFF);
                        }
                    }
                    OnAudio?.Invoke(chunk);
                }

                carried = total - even;
                if (carried == 1) readBuffer[0] = readBuffer[even];
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Reads fail as the process is torn down; only a failure while running is an error.
            if (!token.IsCancellationRequested) _logger.LogError(ex, "Decoder audio read error");
        }
    }

    /// <summary>
    /// A frequency in MHz for a command line. Always a '.' decimal point: on a comma-decimal
    /// locale the default formatting gave rtl_fm "460,125M".
    /// </summary>
    protected static string Mhz(double mhz) => mhz.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Test hook: run the audio reader over a stream.</summary>
    internal Task ReadAudioForTest(Stream stream) => ProcessAudioStream(stream, CancellationToken.None);

    private async Task ProcessMetadataStream(StreamReader reader, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(token);
                if (line != null)
                {
                    OnMetadata?.Invoke(line);
                    ParseMetadata(line);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Error reading decoder metadata");
        }
    }

    protected void RaiseActivity(int? src, int? tgt, string? tone)
    {
        OnActivity?.Invoke(src, tgt, tone);
    }

    protected virtual void ParseMetadata(string line)
    {
        // STRICTER FILTER: Ignore "Sync:" and "P25" to avoid locking on Control Channels (TSBK)
        bool isActivity = 
            line.Contains("Voice") || 
            line.Contains("LDU") || line.Contains("VDU") || // P25 Voice Frames
            line.Contains("HDU") || // P25 Header Data Unit
            line.Contains("TDU") || // P25 Terminator
            (line.Contains("P25") && !line.Contains("TSBK")) || 
            line.Contains("CTCSS") || line.Contains("DCS") || line.Contains("ANALOG") ||
            line.Contains("Slot 1") || line.Contains("Slot 2") || // DMR time slots
            line.Contains("CACH") || // DMR Common Announcement Channel Header
            (line.Contains("DMR") && !line.Contains("SYNC")) || // DMR voice/data frames
            line.Contains("MDC1200");

        if (isActivity)
        {
            int? src = null;
            int? tgt = null;
            string? tone = null;

            if (line.Contains("MDC1200:"))
            {
                var parts = line.Split("MDC1200:");
                if (parts.Length > 1)
                {
                    var idStr = parts[1].Trim().Split(' ').Last();
                    if (int.TryParse(idStr, System.Globalization.NumberStyles.HexNumber, null, out var s)) src = s;
                }
            }
            else if (line.Contains("Source:"))
            {
                var parts = line.Split("Source:");
                if (parts.Length > 1 && int.TryParse(parts[1].Trim().Split(' ')[0], out var s)) src = s;
            }
            else if (line.Contains("Src:"))
            {
                var parts = line.Split("Src:");
                if (parts.Length > 1 && int.TryParse(parts[1].Trim().Split(' ')[0], out var s)) src = s;
            }

            if (line.Contains("Target:"))
            {
                var parts = line.Split("Target:");
                if (parts.Length > 1 && int.TryParse(parts[1].Trim().Split(' ')[0], out var t)) tgt = t;
            }
            else if (line.Contains("Tgt:"))
            {
                var parts = line.Split("Tgt:");
                if (parts.Length > 1 && int.TryParse(parts[1].Trim().Split(' ')[0], out var t)) tgt = t;
            }
            else if (line.Contains("Dst:")) // DMR destination talkgroup
            {
                var parts = line.Split("Dst:");
                if (parts.Length > 1 && int.TryParse(parts[1].Trim().Split(' ')[0], out var t)) tgt = t;
            }

            if (line.Contains("CTCSS:"))
            {
                var parts = line.Split("CTCSS:");
                if (parts.Length > 1) tone = parts[1].Trim().Split(' ')[0] + " Hz";
            }
            else if (line.Contains("DCS:"))
            {
                var parts = line.Split("DCS:");
                if (parts.Length > 1) tone = "D" + parts[1].Trim().Split(' ')[0];
            }

            OnActivity?.Invoke(src, tgt, tone);
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Never blocks: the data is copied onto a bounded queue that a single task writes to the
    /// decoder. If the decoder falls ~0.7 s behind, the oldest audio is dropped. One glitch on
    /// one channel is better than stalling the SDR read loop that feeds every channel.
    /// </remarks>
    public void FeedInput(byte[] data, int offset, int count)
    {
        if (!CanFeedInput)
            throw new InvalidOperationException("Decoder is not in stdin-feed mode. Set InputSource first.");

        var input = _input;
        if (input == null || count <= 0) return;
        input.Writer.TryWrite(data.AsSpan(offset, count).ToArray());
    }

    public void Stop()
    {
        _decodeCts?.Cancel();
        _input?.Writer.TryComplete();
        _input = null;

        var process = _decoderProcess;
        _decoderProcess = null;
        if (process == null) return;
        try
        {
            if (!process.HasExited) process.Kill(true);
        }
        catch (Exception ex) { _logger.LogDebug(ex, "Failed to kill decoder process"); }
        process.Dispose();
    }
}
