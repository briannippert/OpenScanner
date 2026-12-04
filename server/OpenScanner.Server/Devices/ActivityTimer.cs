namespace OpenScanner.Server.Devices;

/// <summary>
/// A re-armable one-shot timer that ends a transmission after a stretch of inactivity.
///
/// Arming is called from several threads at once (the decoder's audio reader, its metadata
/// reader, the tone detector), so swapping the pending timer must be atomic. It used to be a
/// bare <c>Cancel(); field = new CTS</c> sequence: two concurrent arms could both cancel the
/// same old timer, and the one whose new timer got overwritten was never cancelled. That stray
/// timer then fired mid-transmission and cut the recording. In the parallel path the expiry
/// also removed whatever timer was current, orphaning it in turn, so a single race split the
/// rest of a long call into back-to-back 2-second clips.
///
/// Here only the most recently armed timer can expire: an expiry that is no longer current
/// does nothing.
/// </summary>
internal sealed class ActivityTimer
{
    private readonly object _lock = new();
    private readonly TimeProvider _time;
    private CancellationTokenSource? _current;

    /// <param name="time">The clock the countdown runs on; the system clock by default.</param>
    public ActivityTimer(TimeProvider? time = null) => _time = time ?? TimeProvider.System;

    /// <summary>Whether a timer is armed and has not yet expired or been cancelled.</summary>
    public bool IsArmed
    {
        get { lock (_lock) return _current != null; }
    }

    /// <summary>
    /// (Re)start the countdown. Any previously armed timer is cancelled and will not fire;
    /// <paramref name="onExpired"/> runs once, <paramref name="delayMs"/> after the last arm,
    /// unless the timer is re-armed or cancelled first.
    /// </summary>
    public void Arm(int delayMs, Action onExpired)
    {
        // Not disposed: a CancellationTokenSource without its own timer holds nothing that
        // needs releasing, and disposing one another thread may still read races.
        var cts = new CancellationTokenSource();
        var token = cts.Token;
        lock (_lock)
        {
            _current?.Cancel();
            _current = cts;
        }

        Task.Delay(TimeSpan.FromMilliseconds(delayMs), _time, token).ContinueWith(t =>
        {
            if (t.IsCanceled) return;
            lock (_lock)
            {
                if (!ReferenceEquals(_current, cts)) return;
                _current = null;
            }
            onExpired();
        }, TaskScheduler.Default);
    }

    /// <summary>Cancel the pending timer, if any, without firing it.</summary>
    public void Cancel()
    {
        lock (_lock)
        {
            _current?.Cancel();
            _current = null;
        }
    }
}
