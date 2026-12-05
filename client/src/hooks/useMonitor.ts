import { useCallback, useEffect, useRef, useState } from 'react';
import type { Channel } from '../types';

/** How long one press of Monitor holds the squelch open. */
export const MONITOR_SECONDS = 5;

/** Analog modes have a squelch to open; digital audio already plays unsquelched. */
export function canMonitor(mode?: string | null): boolean {
  const m = (mode ?? '').toUpperCase();
  return m === 'NFM' || m === 'FM' || m === 'AM';
}

/**
 * The scanner's "MON" button: holds a channel's squelch open for a few seconds so it can be
 * heard with no signal strong enough to open it. Pressing again stops early. Live audio only —
 * the server never records monitor audio.
 *
 * In hop mode only a held (or locked-on) channel is being received; the server answers 409
 * for anything else, which is reported through `onError`.
 */
export function useMonitor(onError: (msg: string) => void) {
  const [monitoring, setMonitoring] = useState<number | null>(null);
  const timer = useRef<ReturnType<typeof setTimeout> | undefined>(undefined);

  useEffect(() => () => clearTimeout(timer.current), []);

  const post = useCallback(async (frequency: number, seconds: number): Promise<boolean> => {
    try {
      const res = await fetch('/api/scanner/monitor', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ frequency, seconds }),
      });
      if (res.ok) return true;
      const body = await res.json().catch(() => null) as { error?: string } | null;
      onError(body?.error ?? `Monitor failed (the server returned ${res.status}).`);
    } catch {
      onError('Monitor failed: could not reach the server.');
    }
    return false;
  }, [onError]);

  const toggleMonitor = useCallback(async (ch: Channel) => {
    clearTimeout(timer.current);
    if (monitoring !== null && Math.abs(monitoring - ch.frequency) < 0.0001) {
      setMonitoring(null);
      await post(ch.frequency, 0);
      return;
    }
    // Monitoring is one channel at a time: end any other first.
    if (monitoring !== null) void post(monitoring, 0);

    // Live audio needs a running context; this click is the user gesture that allows it.
    if (window.audioCtx && window.audioCtx.state === 'suspended') void window.audioCtx.resume();

    setMonitoring(ch.frequency);
    if (await post(ch.frequency, MONITOR_SECONDS)) {
      timer.current = setTimeout(() => setMonitoring(null), MONITOR_SECONDS * 1000);
    } else {
      setMonitoring(null);
    }
  }, [monitoring, post]);

  return { monitoring, toggleMonitor };
}
