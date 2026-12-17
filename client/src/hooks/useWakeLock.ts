import { useEffect } from 'react';

/**
 * Keeps the screen awake while {@link active}. Keyed on active/idle rather than the scanner
 * status itself, which flips between SCANNING and RECEIVING on every call. A lock that
 * arrives after cleanup has run is released at once; it used to be kept by a dead closure,
 * so the screen never slept again.
 */
export function useWakeLock(active: boolean) {
  useEffect(() => {
    if (!active || !('wakeLock' in navigator) || !navigator.wakeLock) return;
    let cancelled = false;
    let wakeLock: WakeLockSentinel | null = null;
    const request = async () => {
      if (wakeLock) return;
      try {
        const lock = await navigator.wakeLock.request('screen');
        if (cancelled) { lock.release().catch(() => {}); return; }
        wakeLock = lock;
        lock.addEventListener('release', () => { if (wakeLock === lock) wakeLock = null; });
      } catch (err) {
        if (err instanceof Error) console.error(`${err.name}, ${err.message}`);
      }
    };
    void request();
    // The browser drops the lock when the page is hidden; take it again on return.
    const onVisible = () => { if (document.visibilityState === 'visible') void request(); };
    document.addEventListener('visibilitychange', onVisible);
    return () => {
      cancelled = true;
      document.removeEventListener('visibilitychange', onVisible);
      wakeLock?.release().catch(err => console.warn('Failed to release wake lock:', err));
      wakeLock = null;
    };
  }, [active]);
}
