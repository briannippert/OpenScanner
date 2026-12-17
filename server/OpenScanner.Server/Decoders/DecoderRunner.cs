using Microsoft.Extensions.Logging;
using OpenScanner.Server.Interfaces;
using OpenScanner.Server.Models;

namespace OpenScanner.Server.Decoders;

/// <summary>
/// Keeps a decoder running for as long as its channel is wanted. A decoder whose process exits
/// by itself (dsd-fme crashed, rtl_fm could not open the dongle) used to leave the channel
/// silently deaf until the scan was stopped; it is now started again, backing off while it
/// keeps failing.
/// </summary>
internal static class DecoderRunner
{
    internal static readonly TimeSpan FirstRetry = TimeSpan.FromSeconds(1);
    internal static readonly TimeSpan MaxRetry = TimeSpan.FromSeconds(30);

    /// <summary>A run at least this long counts as healthy, so the next failure retries quickly again.</summary>
    internal static readonly TimeSpan HealthyRun = TimeSpan.FromSeconds(60);

    public static async Task RunAsync(IDecoder decoder, Channel channel, ILogger logger, CancellationToken token,
        TimeProvider? time = null)
    {
        time ??= TimeProvider.System;
        var retry = FirstRetry;
        while (!token.IsCancellationRequested)
        {
            var started = time.GetTimestamp();
            try
            {
                await decoder.StartAsync(channel, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Decoder error for {Channel}", channel.AlphaTag);
            }
            if (token.IsCancellationRequested) return;

            if (time.GetElapsedTime(started) >= HealthyRun) retry = FirstRetry;
            logger.LogWarning("Decoder for {Channel} exited; restarting in {Seconds:0.#} s", channel.AlphaTag, retry.TotalSeconds);
            try
            {
                await Task.Delay(retry, time, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            retry = TimeSpan.FromTicks(Math.Min(retry.Ticks * 2, MaxRetry.Ticks));
        }
    }
}
