import { useMemo, useRef, useState } from 'react';

/** How long typing must pause before a typed setting is saved. */
export const TypingDelayMs = 500;

type SaveState = { timer?: ReturnType<typeof setTimeout>; chain: Promise<void>; seq: number };

/**
 * Saves settings optimistically. Each key's saves run one after another, so the server ends
 * on the newest value even when responses would arrive out of order; typed values wait for a
 * pause in typing. A save the server rejects (any non-2xx, not just a network error) puts the
 * last saved value back and reports it, unless a newer edit of the key is already on its way.
 * Keys with an edit in progress are kept when settings are reloaded, so the download-status
 * poll doesn't overwrite a field while it is being typed in.
 */
export function useSettingSaver(setSettings: React.Dispatch<React.SetStateAction<Record<string, string>>>) {
    const saved = useRef<Record<string, string>>({});
    const states = useRef(new Map<string, SaveState>());
    const [error, setError] = useState<string | null>(null);

    // Stable across renders: they use only refs and state setters.
    const api = useMemo(() => {
        const settle = (key: string, state: SaveState, seq: number) => {
            if (state.seq === seq && !state.timer) states.current.delete(key);
        };

        const send = (key: string, value: string, request: () => Promise<Response>, state: SaveState, seq: number) => {
            state.chain = state.chain.then(async () => {
                let ok = false;
                try { ok = (await request()).ok; } catch { ok = false; }
                if (ok) saved.current[key] = value;
                else if (state.seq === seq) {
                    const previous = saved.current[key];
                    setSettings(prev => ({ ...prev, [key]: previous ?? '' }));
                    setError(`Could not save ${key}. The previous value was restored.`);
                }
                settle(key, state, seq);
            });
        };

        const save = (key: string, value: string, request: (() => Promise<Response>) | null, delayMs = 0) => {
            setSettings(prev => ({ ...prev, [key]: value }));
            let state = states.current.get(key);
            if (!state) { state = { chain: Promise.resolve(), seq: 0 }; states.current.set(key, state); }
            const seq = ++state.seq;
            if (state.timer) { clearTimeout(state.timer); state.timer = undefined; }
            if (!request) { settle(key, state, seq); return; }
            const current = state;
            if (delayMs <= 0) send(key, value, request, current, seq);
            else current.timer = setTimeout(() => { current.timer = undefined; send(key, value, request, current, seq); }, delayMs);
        };

        /** Settings fetched from the server, keeping any key with an edit still in progress. */
        const merge = (prev: Record<string, string>, fetched: Record<string, string>) => {
            const next = { ...fetched };
            for (const [key, value] of Object.entries(fetched)) if (!states.current.has(key)) saved.current[key] = value;
            for (const key of states.current.keys()) if (key in prev) next[key] = prev[key];
            return next;
        };

        return { save, merge, clearError: () => setError(null) };
    }, [setSettings]);

    return { ...api, error };
}
