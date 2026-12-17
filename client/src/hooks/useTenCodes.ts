import { useCallback, useEffect, useMemo, useState } from 'react';
import { apiFetch, apiJson } from '../components/common/apiBase';
import { indexOverrides, meaningResolver, stateCode } from '../lib/tenCodes';
import type { Channel, TenCodeOverride } from '../types';

/** The setting holding the state used for channels that don't name one. */
export const TEN_CODE_STATE_SETTING = 'TenCodeState';

/** The user's 10-code changes, and the resolver that transcripts use to explain a code. */
export function useTenCodes(channels: Channel[], settingsOpen: boolean, onError: (message: string) => void) {
  const [overrides, setOverrides] = useState<TenCodeOverride[]>([]);
  const [defaultState, setDefaultState] = useState<string>();

  const refresh = useCallback(async () => {
    const list = await apiJson<TenCodeOverride[]>('/api/tencodes');
    if (Array.isArray(list)) setOverrides(list);
  }, []);
  // eslint-disable-next-line react-hooks/set-state-in-effect -- loads from the server; state is set after the await
  useEffect(() => { void refresh(); }, [refresh]);

  // Read again whenever Settings closes, since that is where it is chosen.
  useEffect(() => {
    if (settingsOpen) return;
    let current = true;
    void apiJson<Record<string, string>>('/api/settings').then(settings => {
      if (current && settings) setDefaultState(stateCode(settings[TEN_CODE_STATE_SETTING]));
    });
    return () => { current = false; };
  }, [settingsOpen]);

  const send = useCallback(async (what: string, state: string, code: string, init: RequestInit) => {
    try {
      const res = await apiFetch(`/api/tencodes/${state}/${code}`, init);
      if (!res.ok) onError(`${what} failed (the server returned ${res.status}).`);
      else await refresh();
      return res.ok;
    } catch {
      onError(`${what} failed: could not reach the server.`);
      return false;
    }
  }, [onError, refresh]);

  const save = useCallback(({ state, code, meaning, hidden }: TenCodeOverride) => send('Saving the 10-code', state, code, {
    method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ meaning, hidden }),
  }), [send]);
  const reset = useCallback((state: string, code: string) =>
    send('Resetting the 10-code', state, code, { method: 'DELETE' }), [send]);

  const index = useMemo(() => indexOverrides(overrides), [overrides]);
  const meaningFor = useMemo(() => meaningResolver(channels, defaultState, index), [channels, defaultState, index]);

  return { overrides: index, defaultState, meaningFor, refresh, save, reset };
}
