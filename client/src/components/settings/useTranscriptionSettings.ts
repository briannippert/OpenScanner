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

/**
 * What the Transcription page shows beyond the settings themselves: the model download, the remote server and the
 * history analysis. Settings holds it rather than the page, so it survives moving between pages.
 */
export function useTranscriptionSettings(open: boolean, settings: Record<string, string>, fetchSettings: () => Promise<void>) {
    const [remoteModels, setRemoteModels] = useState<RemoteModel[]>([]);
    const [remoteHealth, setRemoteHealth] = useState<TestStatus>({ status: 'idle', message: '' });
    // Whether the remote server offers AI call analysis (its OpenAPI document lists
    // /transmission). The AI setting is hidden unless it does.
    const [aiFound, setAiFound] = useState(false);
    const [aiBackfill, setAiBackfill] = useState<AiBackfillStatus | null>(null);
    // How far back "Analyze history" goes: a day count, or 'all'. A short range by default so a
    // first run doesn't queue months of calls on the remote server at once.
    const [aiBackfillRange, setAiBackfillRange] = useState<string>('1');

    const backend = settings['TranscriptionBackend'] || 'local';
    const remoteUrl = settings['RemoteTranscriptionUrl'] || '';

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

    // When the remote backend is selected, query the server for the models it has
    // installed to populate the dropdown. Debounced so typing the URL doesn't spam it.
    useEffect(() => {
        if (!open || backend !== 'remote' || !remoteUrl) return;
        let cancelled = false;
        const run = async () => {
            try {
                const res = await apiFetch(`/api/transcription/remote/models?url=${encodeURIComponent(remoteUrl)}`);
                if (cancelled) return;
                setRemoteModels(res.ok ? await res.json() : []);
            } catch {
                if (!cancelled) setRemoteModels([]);
            }
        };
        const id = setTimeout(run, 500);
        return () => { cancelled = true; clearTimeout(id); };
    }, [open, backend, remoteUrl]);

    const probing = open && backend === 'remote' && !!remoteUrl;
    const aiSupported = probing && aiFound;

    // Probe the remote server for AI call analysis whenever its URL changes. Debounced
    // like the models fetch; the server checks /swagger/v1/swagger.json for /transmission.
    useEffect(() => {
        if (!probing) return;
        let cancelled = false;
        const id = setTimeout(async () => {
            const caps = await apiJson<AiCapabilities>(`/api/ai/capabilities?url=${encodeURIComponent(remoteUrl)}`);
            if (!cancelled) setAiFound(caps?.supported ?? false);
        }, 500);
        return () => { cancelled = true; clearTimeout(id); };
    }, [probing, remoteUrl]);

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

    const testRemoteServer = async () => {
        if (!remoteUrl) return;
        setRemoteHealth({ status: 'testing', message: 'Testing…' });
        try {
            const res = await apiFetch(`/api/transcription/remote/health?url=${encodeURIComponent(remoteUrl)}`);
            const data = await res.json();
            if (res.ok && data.ok) {
                const h = data.health || {};
                const accel = h.acceleration ? ` (${h.acceleration})` : '';
                setRemoteHealth({ status: 'ok', message: `Connected${accel}` });
            } else {
                setRemoteHealth({ status: 'error', message: data.error || 'Server unreachable' });
            }
        } catch {
            setRemoteHealth({ status: 'error', message: 'Server unreachable' });
        }
    };

    return {
        backend, remoteUrl, modelStatus, modelFailed, remoteModels, remoteHealth, testRemoteServer,
        aiSupported, aiEnabled, aiBackfill, aiBackfillRange, setAiBackfillRange, controlAiBackfill,
    };
}

export type TranscriptionSettings = ReturnType<typeof useTranscriptionSettings>;
