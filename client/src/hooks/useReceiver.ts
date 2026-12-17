import { useCallback, useEffect, useRef, useState } from 'react';
import { apiFetch, apiJson } from '../components/common/apiBase';
import type { ReceiverInfo } from '../types';

/** What an older server, or one that can't be reached, is taken to be. */
const SDR: ReceiverInfo = { name: 'SDR', isSdr: true, hasSdr: true, zones: [], zone: null };
/** How often a radio's zone is re-read, since another browser can change it. */
const POLL_MS = 10000;

const isReceiver = (v: unknown): v is ReceiverInfo =>
  !!v && typeof v === 'object' && typeof (v as ReceiverInfo).isSdr === 'boolean' && Array.isArray((v as ReceiverInfo).zones);

/**
 * What the scanner receives with. A radio with its own channels (the DM-1701) lists its zones
 * here; `onChannelsChanged` is called when its channels may have been replaced. `connected` is
 * about that radio, not an SDR beside it.
 */
export function useReceiver(connected: boolean | undefined, onChannelsChanged: () => void, onError: (msg: string) => void) {
  const [receiver, setReceiver] = useState<ReceiverInfo>(SDR);
  const [changingZone, setChangingZone] = useState(false);
  const zone = useRef<number | null>(null);
  // Bumped by each zone change: a poll that started before it carries the old zone, and
  // applying it flipped the zone back (and reloaded the channels twice).
  const generation = useRef(0);

  const apply = useCallback((info: ReceiverInfo) => {
    setReceiver({ ...info, hasSdr: info.hasSdr ?? info.isSdr });
    if (info.zone !== zone.current) {
      zone.current = info.zone;
      onChannelsChanged();
    }
  }, [onChannelsChanged]);

  const { isSdr } = receiver;
  useEffect(() => {
    let cancelled = false;
    const load = async () => {
      const started = generation.current;
      const info = await apiJson<unknown>('/api/receiver');
      if (!cancelled && started === generation.current && isReceiver(info)) apply(info);
    };
    void load();
    if (isSdr) return () => { cancelled = true; };
    // The radio's channels are read again whenever it reconnects.
    if (connected) onChannelsChanged();
    const id = setInterval(load, POLL_MS);
    return () => { cancelled = true; clearInterval(id); };
  }, [connected, isSdr, apply, onChannelsChanged]);

  const setZone = useCallback(async (next: number) => {
    setChangingZone(true);
    const mine = ++generation.current;
    try {
      const res = await apiFetch('/api/receiver/zone', {
        method: 'PUT',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ zone: next }),
      });
      const info: unknown = res.ok ? await res.json() : null;
      if (mine !== generation.current) return; // a newer change is on its way
      if (isReceiver(info)) apply(info);
      else onError('Could not change the zone. Is the radio connected?');
    } catch {
      onError('Could not change the zone: could not reach the server.');
    } finally {
      setChangingZone(false);
    }
  }, [apply, onError]);

  return { receiver, changingZone, setZone };
}
