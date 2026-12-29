import { useEffect, useState } from 'react';
import { apiFetch, apiJson } from '../common/apiBase';
import type { AiCapabilities } from '../../types';
import type { TestStatus } from './useNtfyTest';

interface RemoteModel {
    id: string;
    label: string;
}

/** Status of the history analysis job (GET /api/ai/backfill). */
interface AiBackfillStatus {
    running: boolean;
    total: number;
    processed: number;
    succeeded: number;
    failed: number;
    message?: string | null;
}

/** The setting with the extra AI servers' URLs, as a JSON array. */
export const EXTRA_SERVERS_KEY = 'ExtraAiServerUrls';

const parseExtraServers = (raw?: string): string[] => {
    try {
        const urls: unknown = JSON.parse(raw || '[]');
        return Array.isArray(urls) ? urls.filter(u => typeof u === 'string') : [];
    } catch {
        return [];
    }
};

const IDLE: TestStatus = { status: 'idle', message: '' };

/**
 * What the Transcription page shows beyond the settings themselves: the model download, the remote server and the
 * history analysis. Settings holds it rather than the page, so it survives moving between pages.
 */
export function useTranscriptionSettings(open: boolean, settings: Record<string, string>, fetchSettings: () => Promise<void>) {
    // What is known of each AI server, by URL.
    const [modelsByUrl, setModelsByUrl] = useState<Record<string, RemoteModel[]>>({});
    const [healthByUrl, setHealthByUrl] = useState<Record<string, TestStatus>>({});
    // Whether it offers AI call analysis. The AI setting is hidden unless a server does.
    const [aiByUrl, setAiByUrl] = useState<Record<string, boolean>>({});
    const [aiBackfill, setAiBackfill] = useState<AiBackfillStatus | null>(null);
    // How far back "Analyze history" goes: a day count, or 'all'. A short range by default so a
    // first run doesn't queue months of calls on the remote server at once.
    const [aiBackfillRange, setAiBackfillRange] = useState<string>('1');

    const backend = settings['TranscriptionBackend'] || 'local';
    const remoteUrl = settings['RemoteTranscriptionUrl'] || '';
    const extraUrls = parseExtraServers(settings[EXTRA_SERVERS_KEY]);

    // Until the selected model is ready, poll settings so its status updates: quickly while it
    // downloads, slowly after a failure, which the server retries by itself.
    const modelStatus = settings['TranscriptionModelStatus'];
    const selectedModel = settings['TranscriptionModel'];
    const modelPending = backend === 'local' && !!selectedModel && modelStatus !== `ready:${selectedModel}`;
    const modelFailed = modelPending && /^(fallback|error):/.test(modelStatus ?? '') && modelStatus.split(':')[1] === selectedModel;
    useEffect(() => {
        if (!open || !modelPending) return;
        const id = setInterval(fetchSettings, modelFailed ? 15000 : 3000);
        return () => clearInterval(id);
    }, [open, modelPending, modelFailed, fetchSettings]);

    // Ask every server for its models and for AI call analysis (the server checks its OpenAPI
    // document for /transmission) whenever a URL changes. Debounced so typing doesn't spam them.
    const probing = open && backend === 'remote';
    const serverList = [...new Set([remoteUrl, ...extraUrls].filter(u => u.trim()))].join('\n');
    useEffect(() => {
        if (!probing || !serverList) return;
        let cancelled = false;
        const id = setTimeout(() => {
            for (const url of serverList.split('\n')) {
                const query = `?url=${encodeURIComponent(url)}`;
                void apiJson<RemoteModel[]>(`/api/transcription/remote/models${query}`).then(models => {
                    if (!cancelled) setModelsByUrl(prev => ({ ...prev, [url]: models ?? [] }));
                });
                void apiJson<AiCapabilities>(`/api/ai/capabilities${query}`).then(caps => {
                    if (!cancelled) setAiByUrl(prev => ({ ...prev, [url]: caps?.supported ?? false }));
                });
            }
        }, 500);
        return () => { cancelled = true; clearTimeout(id); };
    }, [probing, serverList]);

    const remoteModels = modelsByUrl[remoteUrl] ?? [];
    const aiSupported = probing && serverList.split('\n').some(url => aiByUrl[url]);
    const remoteModel = settings['RemoteTranscriptionModel'];
    /** Whether a server is known not to have the selected model, so it can't transcribe with it. */
    const lacksModel = (url: string) => {
        const models = modelsByUrl[url] ?? [];
        return !!remoteModel && models.length > 0 && !models.some(m => m.id === remoteModel);
    };

    // History analysis progress: fetched once when the row appears, then polled while it runs.
    const aiEnabled = settings['AiFeaturesEnabled'] === 'true';
    const aiBackfillRunning = aiBackfill?.running ?? false;
    useEffect(() => {
        if (!open || !aiSupported || !aiEnabled) return;
        let cancelled = false;
        const load = async () => {
            const b = await apiJson<AiBackfillStatus>('/api/ai/backfill');
            if (!cancelled && b) setAiBackfill(b);
        };
        void load();
        if (!aiBackfillRunning) return () => { cancelled = true; };
        const id = setInterval(load, 2000);
        return () => { cancelled = true; clearInterval(id); };
    }, [open, aiSupported, aiEnabled, aiBackfillRunning]);

    const controlAiBackfill = async (action: 'start' | 'stop') => {
        const query = action === 'start' && aiBackfillRange !== 'all' ? `?days=${aiBackfillRange}` : '';
        const b = await apiJson<AiBackfillStatus>(`/api/ai/backfill/${action}${query}`, { method: 'POST' });
        if (b) setAiBackfill(b);
    };

    const testRemoteServer = async (url: string) => {
        const setHealth = (health: TestStatus) => setHealthByUrl(prev => ({ ...prev, [url]: health }));
        setHealth({ status: 'testing', message: 'Testing…' });
        try {
            const res = await apiFetch(`/api/transcription/remote/health?url=${encodeURIComponent(url)}`);
            const data = await res.json();
            if (res.ok && data.ok) {
                const h = data.health || {};
                const accel = h.acceleration ? ` (${h.acceleration})` : '';
                setHealth({ status: 'ok', message: `Connected${accel}` });
            } else {
                setHealth({ status: 'error', message: data.error || 'Server unreachable' });
            }
        } catch {
            setHealth({ status: 'error', message: 'Server unreachable' });
        }
    };

    const healthOf = (url: string) => healthByUrl[url] ?? IDLE;

    return {
        backend, remoteUrl, modelStatus, modelFailed, remoteModels, extraUrls, lacksModel, healthOf, testRemoteServer,
        aiSupported, aiEnabled, aiBackfill, aiBackfillRange, setAiBackfillRange, controlAiBackfill,
    };
}

export type TranscriptionSettings = ReturnType<typeof useTranscriptionSettings>;
