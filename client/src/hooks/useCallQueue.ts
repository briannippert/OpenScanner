import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { callBefore, callsAfter, newestCall } from '../lib/callQueue';
import type { CallLog } from '../types';

type Play = (id: string, filename: string, duration?: number, label?: string, continuing?: boolean) => Promise<void>;

/** Recordings that fail to load in a row before playing all gives up: the server is probably gone. */
const MAX_FAILURES = 3;

/**
 * Moves playback along the calls on screen: to the next or previous one, or through all of them in the order they were
 * heard. It follows the list as it is now, so it keeps to the current filter and picks up calls that arrive meanwhile.
 */
export function useCallQueue(play: Play, stopAudio: () => void, playingId: string | null) {
  const [calls, setCalls] = useState<readonly CallLog[]>([]);
  const [current, setCurrent] = useState<CallLog | null>(null);
  const [playingAll, setPlayingAll] = useState(false);
  const failures = useRef(0);

  // The callbacks below read the newest values through here, so they stay stable for the memoized rows.
  const latest = useRef({ calls, current, playingAll, playingId, play });
  useEffect(() => { latest.current = { calls, current, playingAll, playingId, play }; });

  const start = useCallback((call: CallLog) => {
    setCurrent(call);
    void latest.current.play(call.id, call.audio_path!, call.duration, call.alphaTag, true);
  }, []);

  /** Play one call, or stop it if it is the one playing. */
  const playOne = useCallback((id: string, filename: string, duration?: number, label?: string) => {
    setPlayingAll(false);
    setCurrent(latest.current.calls.find(c => c.id === id) ?? null);
    void latest.current.play(id, filename, duration, label);
  }, []);

  /** Play this call and then every later one in the list. */
  const playFrom = useCallback((call: CallLog) => {
    failures.current = 0;
    setPlayingAll(true);
    if (latest.current.playingId === call.id) setCurrent(call); // already playing: just carry on after it
    else start(call);
  }, [start]);

  const step = useCallback((direction: 'next' | 'previous') => {
    const { calls: list, current: from, playingId: id } = latest.current;
    // Nothing is playing, so there is nothing to move from.
    const target = id == null ? newestCall(list)
      : !from ? undefined
      : direction === 'next' ? callsAfter(list, from)[0] : callBefore(list, from);
    if (target) start(target);
  }, [start]);
  const playNext = useCallback(() => step('next'), [step]);
  const playPrevious = useCallback(() => step('previous'), [step]);

  const stop = useCallback(() => {
    setPlayingAll(false);
    stopAudio();
  }, [stopAudio]);

  /** A recording finished, or could not be loaded. Returns whether another one follows. */
  const onEnded = useCallback((ok: boolean): boolean => {
    const { calls: list, current: from, playingAll: all } = latest.current;
    if (!all || !from) return false;
    failures.current = ok ? 0 : failures.current + 1;
    const next = failures.current < MAX_FAILURES ? callsAfter(list, from)[0] : undefined;
    if (!next) {
      setPlayingAll(false);
      return false;
    }
    start(next);
    return true;
  }, [start]);

  const remaining = useMemo(() => (playingAll && current ? callsAfter(calls, current).length : 0), [playingAll, current, calls]);

  return { setCalls, playOne, playFrom, playNext, playPrevious, stop, onEnded, playingAll, remaining };
}
