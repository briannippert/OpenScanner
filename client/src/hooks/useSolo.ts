import { useCallback, useEffect, useMemo, useState } from 'react';
import type { Channel } from '../types';
import { toSoloed, type SoloedChannel } from '../lib/solo';

// Per tab, not localStorage: each tab listens for itself, and a solo forgotten last week shouldn't silence today.
const STORAGE_KEY = 'soloChannel';

function load(): SoloedChannel | null {
  try {
    const saved = JSON.parse(sessionStorage.getItem(STORAGE_KEY) ?? 'null');
    return saved && typeof saved.id === 'number' && typeof saved.frequency === 'number' ? saved : null;
  } catch {
    return null;
  }
}

/** The one channel this tab listens to, if any. Only this tab's live audio changes. */
export function useSolo(channels: Channel[]) {
  const [stored, setStored] = useState(load);

  // Follow edits to the channel, and drop the solo once it is gone. An empty list usually means
  // it hasn't loaded (or failed to), so that decides nothing.
  const current = stored && channels.find(c => c.id === stored.id);
  if (stored && !current && channels.length > 0) {
    setStored(null);
  } else if (stored && current) {
    const next = toSoloed(current);
    if (next.alphaTag !== stored.alphaTag || next.frequency !== stored.frequency || next.receiver !== stored.receiver) setStored(next);
  }

  useEffect(() => {
    try {
      if (stored) sessionStorage.setItem(STORAGE_KEY, JSON.stringify(stored));
      else sessionStorage.removeItem(STORAGE_KEY);
    } catch { /* storage unavailable */ }
  }, [stored]);

  const toggleSolo = useCallback((c: Channel) =>
    setStored(s => (s?.id === c.id || c.id == null ? null : toSoloed(c))), []);
  const clearSolo = useCallback(() => setStored(null), []);

  return useMemo(() => ({ solo: stored, toggleSolo, clearSolo }), [stored, toggleSolo, clearSolo]);
}
