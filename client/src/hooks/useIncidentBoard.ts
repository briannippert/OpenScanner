import { useCallback, useEffect, useReducer, useState } from 'react';
import { apiJson } from '../components/common/apiBase';
import { BOARD_AGE_MS, boardReducer, emptyBoard } from '../lib/incidentBoard';
import type { AiCapabilities, CallLog, IncidentCall, IncidentSummary } from '../types';
import { useLiveLogs } from './useLiveLogs';

/** The most calls the server returns at once. */
const QUERY_LIMIT = 5000;
/** How often ages, highlights and quiet incidents are brought up to date. */
const TICK_MS = 10_000;
const RETRY_MS = 30_000;
/** How long the first load waits for the live feed, so nothing falls between the two. */
const CONNECT_WAIT_MS = 2000;

/** The last day's incidents, kept live. Loaded again after a reconnect, for what was missed. */
export function useIncidentBoard() {
  const [board, dispatch] = useReducer(boardReducer, undefined, () => emptyBoard(Date.now()));
  const [caps, setCaps] = useState<AiCapabilities | null>(null);
  const [failed, setFailed] = useState(false);

  const connected = useLiveLogs(
    useCallback((log: CallLog) => dispatch({ type: 'log', log, now: Date.now() }), []),
    useCallback((summary: IncidentSummary) => dispatch({ type: 'summary', summary, now: Date.now() }), []),
  );

  useEffect(() => {
    void apiJson<AiCapabilities>('/api/ai/capabilities').then(c => setCaps(c ?? { supported: false, enabled: false }));
  }, []);

  useEffect(() => {
    const id = setInterval(() => dispatch({ type: 'tick', now: Date.now() }), TICK_MS);
    return () => clearInterval(id);
  }, []);

  const { loaded } = board;
  // Without the live feed there is still the first load to do, but nothing to do again.
  const wanted = connected || !loaded;
  useEffect(() => {
    if (!wanted) return;
    let cancelled = false;
    let timer: ReturnType<typeof setTimeout> | undefined;
    const load = async () => {
      dispatch({ type: 'loading' });
      const since = new Date(Date.now() - BOARD_AGE_MS).toISOString();
      const calls = await apiJson<IncidentCall[]>(`/api/ai/incidents?since=${encodeURIComponent(since)}&limit=${QUERY_LIMIT}`);
      if (cancelled) return;
      setFailed(!calls);
      if (calls) dispatch({ type: 'loaded', calls, now: Date.now() });
      else timer = setTimeout(load, RETRY_MS);
    };
    if (connected) void load();
    else timer = setTimeout(load, CONNECT_WAIT_MS);
    return () => { cancelled = true; clearTimeout(timer); };
  }, [connected, wanted]);

  return { board, dispatch, connected, caps, failed };
}
