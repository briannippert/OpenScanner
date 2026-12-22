import { calibration } from '../../lib/radios';
import React, { createContext, memo, use, useState, useEffect, useRef, useMemo, useCallback, Suspense } from 'react';
import {
    Button, Switch,
    Box, CircularProgress, TextField,
    Typography, LinearProgress, Select, MenuItem, Snackbar, Alert,
    List, ListItemButton, ListItemIcon, ListItemText, ListSubheader, Tabs, Tab, Badge, useMediaQuery,
} from '@mui/material';
import { useTheme } from '@mui/material/styles';
import SettingsIcon from '@mui/icons-material/Settings';
import DeleteForeverIcon from '@mui/icons-material/DeleteForever';
import MonitorIcon from '@mui/icons-material/Monitor';
import DownloadIcon from '@mui/icons-material/Download';
import RestartAltIcon from '@mui/icons-material/RestartAlt';
import GraphicEqIcon from '@mui/icons-material/GraphicEq';
import SubtitlesIcon from '@mui/icons-material/Subtitles';
import SettingsInputAntennaIcon from '@mui/icons-material/SettingsInputAntenna';
import NotificationsIcon from '@mui/icons-material/Notifications';
import CallIcon from '@mui/icons-material/Call';
import StorageIcon from '@mui/icons-material/Storage';
import SystemUpdateIcon from '@mui/icons-material/SystemUpdate';
import BugReportIcon from '@mui/icons-material/BugReport';
import PowerSettingsNewIcon from '@mui/icons-material/PowerSettingsNew';
import DashboardIcon from '@mui/icons-material/Dashboard';
import ViewQuiltIcon from '@mui/icons-material/ViewQuilt';
import ViewAgendaIcon from '@mui/icons-material/ViewAgenda';
import SegmentedControl from '../common/SegmentedControl';
import { useDashboardLayout, type DashboardLayout } from '../../hooks/useDashboardLayout';
import { useHideIncompleteRadioIds } from '../../hooks/useRadioIdVisibility';
import FormDialog from '../common/FormDialog';
import { apiBase, apiFetch, apiJson } from '../common/apiBase';
import type { AiCapabilities, ScannerState, UpdateState } from '../../types';
import { SETTINGS_PAGES, type SettingsFocus, type SettingsSection } from './settingsSections';
import { isDesktopApp } from '../../lib/desktop';
import NumberField from './NumberField';
import RadiosSection from './RadiosSection';
import GainControl from './GainControl';
import { useRadios } from '../../hooks/useRadios';
import { TEN_CODE_STATE_SETTING } from '../../hooks/useTenCodes';
import { US_STATES } from '../../lib/tenCodes';
import { formatDuration } from '../../lib/stats';
import { SystemDebugPanel, UpdatePanel } from '../../lazyDialogs';

interface StorageInfo {
    recordingsBytes: number;
    recordingsCount: number;
    databaseBytes: number;
    diskFreeBytes: number;
    diskTotalBytes: number;
}

interface RemoteModel {
    id: string;
    label: string;
}

/** GET /api/system/power: whether this server may reboot the host, and how long it has been up. */
interface PowerStatus {
    canReboot: boolean;
    reason?: string | null;
    rebootPending: boolean;
    /** Seconds since the host booted. */
    uptimeSeconds?: number;
}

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
function useSettingSaver(setSettings: React.Dispatch<React.SetStateAction<Record<string, string>>>) {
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

type RemoteHealth = { status: 'idle' | 'testing' | 'ok' | 'error'; message: string };

/** Status of the history analysis job (GET /api/ai/backfill). */
interface AiBackfillStatus {
    running: boolean;
    total: number;
    processed: number;
    succeeded: number;
    failed: number;
    message?: string | null;
}

interface Props {
    open: boolean;
    onClose: () => void;
    onRecordingsDeleted?: () => void;
    /** Live scanner state, for the measured frequency offset shown beside the PPM setting. */
    scannerState?: ScannerState;
    /** Open RF Spectrum Debug. Settings closes itself first; this just opens the tool. */
    onOpenData?: (protocol: 'P25' | 'DMR') => void;
    onOpenRfDebug?: () => void;
    /** Open the 10-code editor, a dialog of its own like RF debug. */
    onOpenTenCodes?: () => void;
    /** False when the only receiver is a radio, which has no tuner settings here. */
    hasSdr?: boolean;
    /** The page showing. Optional: without it Settings keeps track of the page itself. */
    section?: SettingsSection;
    onSectionChange?: (section: SettingsSection) => void;
    /** A setting to scroll to and mark, when Settings was opened from a search for it. */
    focus?: SettingsFocus | null;
    /** Marks the Software Update page while a newer release is waiting. */
    updateAvailable?: boolean;
    /** Live update console and state from the control WebSocket, for the Software Update page. */
    updateLog?: string[];
    updateState?: UpdateState;
    onSeedUpdate?: (lines: string[], state: UpdateState) => void;
    /** Downloads the support package. The System Debug panel on the Diagnostics page shows only when this is given. */
    onDownloadSupport?: () => void;
}

const NO_LOG: string[] = [];
const noSeed = () => {};

const formatBytes = (bytes: number): string => {
    if (!bytes || bytes < 0) return '0 B';
    const units = ['B', 'KB', 'MB', 'GB', 'TB'];
    const i = Math.min(Math.floor(Math.log(bytes) / Math.log(1024)), units.length - 1);
    return `${(bytes / Math.pow(1024, i)).toFixed(i === 0 ? 0 : 1)} ${units[i]}`;
};

// Whisper models offered in the UI. Larger = more accurate but slower on a Pi.
const TRANSCRIPTION_MODELS: { value: string; label: string }[] = [
    { value: 'large-v3-turbo-q5_0', label: 'Large v3 Turbo (q5) — most accurate, recommended' },
    { value: 'large-v3-turbo', label: 'Large v3 Turbo — most accurate, larger' },
    { value: 'medium.en', label: 'Medium (English) — accurate' },
    { value: 'small.en', label: 'Small (English) — balanced' },
    { value: 'base.en', label: 'Base (English) — fast' },
    { value: 'tiny.en', label: 'Tiny (English) — fastest' },
];

// Format the raw TranscriptionModelStatus setting: "ready:small.en", "downloading:small.en",
// "fallback:small.en: message" (another model is in use) or "error:small.en: message"
// (nothing is transcribed). A problem is shown as an alert rather than in the status text.
const parseModelStatus = (raw?: string): { text: string; problem?: { severity: 'warning' | 'error'; message: string } } => {
    if (!raw) return { text: '' };
    if (raw.startsWith('downloading')) {
        const m = raw.split(':')[1];
        return { text: `Downloading${m ? ` ${m}` : ''}…` };
    }
    if (raw.startsWith('ready')) return { text: 'Ready' };
    const problem = /^(fallback|error):(?:[\w.-]+:)?\s*(.*)$/s.exec(raw);
    if (problem) {
        return { text: 'Download failed', problem: { severity: problem[1] === 'error' ? 'error' : 'warning', message: problem[2] } };
    }
    return { text: raw };
};

// A titled, bordered settings section (card).
const Section: React.FC<{ title?: string; children: React.ReactNode }> = ({ title, children }) => (
    <Box sx={{ border: '1px solid', borderColor: 'surface.border', borderRadius: 2, p: 2, mb: 2, bgcolor: 'surface.base' }}>
        {title && (
            <Typography variant="subtitle2" sx={{ fontWeight: 700, letterSpacing: 0.5, textTransform: 'uppercase', color: 'text.secondary', mb: 1.5 }}>
                {title}
            </Typography>
        )}
        {children}
    </Box>
);

const FocusContext = createContext<SettingsFocus | null>(null);
// Rows remount while settings reload; scroll to a searched-for one only the first time.
const scrolledTo = new WeakSet<SettingsFocus>();

// One settings row: label + description on the left, control on the right.
// On a narrow screen a wide control (a select, a text field) wraps under the label.
const Row: React.FC<{ label: string; description?: string; control: React.ReactNode }> = ({ label, description, control }) => {
    const focus = use(FocusContext);
    const focused = focus?.setting === label;
    const ref = useRef<HTMLDivElement>(null);
    useEffect(() => {
        if (!focus || !focused || scrolledTo.has(focus)) return;
        scrolledTo.add(focus);
        ref.current?.scrollIntoView?.({ block: 'center' });
    }, [focus, focused]);
    return (
    <Box ref={ref} data-focused={focused || undefined} sx={{
        display: 'flex', flexWrap: 'wrap', alignItems: 'center', justifyContent: 'space-between', columnGap: 2, rowGap: 1, py: 0.75,
        ...(focused && { mx: -1, px: 1, borderRadius: 1, bgcolor: 'action.selected', boxShadow: (t) => `inset 3px 0 0 ${t.palette.primary.main}` }),
    }}>
        <Box sx={{ flex: '1 1 180px', minWidth: 0 }}>
            <Typography variant="body2" fontWeight={600}>{label}</Typography>
            {description && <Typography variant="caption" color="text.secondary">{description}</Typography>}
        </Box>
        <Box sx={{ flexShrink: 0, maxWidth: '100%' }}>{control}</Box>
    </Box>
    );
};

const BOOT_TIME_FORMAT: Intl.DateTimeFormatOptions = { month: 'short', day: 'numeric', hour: 'numeric', minute: '2-digit' };

// The host's uptime, counted on from when the power status was fetched. Its own component,
// so the ticking re-renders only this row.
const UptimeRow: React.FC<{ bootedAt: number }> = ({ bootedAt }) => {
    const [now, setNow] = useState(() => Date.now());
    useEffect(() => {
        const id = setInterval(() => setNow(Date.now()), 30_000);
        return () => clearInterval(id);
    }, []);
    return (
        <Row
            label="Uptime"
            description={`Running since ${new Date(bootedAt).toLocaleString(undefined, BOOT_TIME_FORMAT)}, the last time the device started.`}
            control={<Typography variant="body2" sx={{ fontFamily: 'monospace', fontWeight: 600 }}>{formatDuration((now - bootedAt) / 1000)}</Typography>}
        />
    );
};

const SettingsManager: React.FC<Props> = ({
    open, onClose, onRecordingsDeleted, scannerState, onOpenData, onOpenRfDebug, onOpenTenCodes, hasSdr = true,
    section: sectionProp, onSectionChange, focus = null, updateAvailable,
    updateLog = NO_LOG, updateState = 'idle', onSeedUpdate = noSeed, onDownloadSupport,
}) => {
    // RF Spectrum Debug is a dialog of its own, so leave Settings before opening it.
    const openTool = (openIt: () => void) => () => { onClose(); openIt(); };

    const theme = useTheme();
    const narrow = useMediaQuery(theme.breakpoints.down('sm'));
    const [dashboardLayout, setDashboardLayout] = useDashboardLayout();
    const [hideIncompleteRadioIds, setHideIncompleteRadioIds] = useHideIncompleteRadioIds();
    const [ownSection, setOwnSection] = useState<SettingsSection>('transcription');
    const requested = sectionProp ?? ownSection;
    // While an update runs Settings stays open and on the Software Update page.
    const [updateBusy, setUpdateBusy] = useState(false);

    const [settings, setSettings] = useState<Record<string, string>>({});
    const saver = useSettingSaver(setSettings);

    const { merge: mergeSettings } = saver;
    const fetchSettings = useCallback(async () => {
        setLoading(true);
        try {
            const res = await apiFetch('/api/settings');
            if (res.ok) {
                const data = await res.json();
                setSettings(prev => mergeSettings(prev, data));
            }
        } catch (error) {
            console.error("Failed to fetch settings", error);
        } finally {
            setLoading(false);
        }
    }, [mergeSettings]);

    const [systemInfo, setSystemInfo] = useState<Record<string, string>>({});
    const [loading, setLoading] = useState(false);
    const [storage, setStorage] = useState<StorageInfo | null>(null);
    const [confirmDelete, setConfirmDelete] = useState(false);
    const [deleting, setDeleting] = useState(false);
    // undefined while loading, null when the server doesn't say (an older server).
    const [power, setPower] = useState<PowerStatus | null | undefined>(undefined);
    // When the host booted (ms), worked out from the uptime it reported; null if unknown.
    const [bootedAt, setBootedAt] = useState<number | null>(null);
    const [confirmReboot, setConfirmReboot] = useState(false);
    const [rebooting, setRebooting] = useState(false);
    const [rebootError, setRebootError] = useState('');
    const [remoteModels, setRemoteModels] = useState<RemoteModel[]>([]);
    const [remoteHealth, setRemoteHealth] = useState<RemoteHealth>({ status: 'idle', message: '' });
    const [ntfyTest, setNtfyTest] = useState<RemoteHealth>({ status: 'idle', message: '' });
    // Whether the remote server offers AI call analysis (its OpenAPI document lists
    // /transmission). The AI setting is hidden unless it does.
    const [aiSupported, setAiSupported] = useState(false);
    const [aiBackfill, setAiBackfill] = useState<AiBackfillStatus | null>(null);
    // How far back "Analyze history" goes: a day count, or 'all'. A short range by default so a
    // first run doesn't queue months of calls on the remote server at once.
    const [aiBackfillRange, setAiBackfillRange] = useState<string>('1');

    const sdrs = useRadios(open);

    const backend = settings['TranscriptionBackend'] || 'local';
    const remoteUrl = settings['RemoteTranscriptionUrl'] || '';

    useEffect(() => {
        if (open) {
            fetchSettings();
            fetchSystemInfo();
            fetchStorage();
            setPower(undefined);
            void apiJson<PowerStatus>('/api/system/power').then(p => {
                setPower(p ?? null);
                setBootedAt(p?.uptimeSeconds != null ? Date.now() - p.uptimeSeconds * 1000 : null);
            });
        }
    }, [open, fetchSettings]);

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

    // Probe the remote server for AI call analysis whenever its URL changes. Debounced
    // like the models fetch; the server checks /swagger/v1/swagger.json for /transmission.
    useEffect(() => {
        if (!open || backend !== 'remote' || !remoteUrl) {
            setAiSupported(false);
            return;
        }
        let cancelled = false;
        const id = setTimeout(async () => {
            const caps = await apiJson<AiCapabilities>(`/api/ai/capabilities?url=${encodeURIComponent(remoteUrl)}`);
            if (!cancelled) setAiSupported(caps?.supported ?? false);
        }, 500);
        return () => { cancelled = true; clearTimeout(id); };
    }, [open, backend, remoteUrl]);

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

    const sendNtfyTest = async () => {
        setNtfyTest({ status: 'testing', message: 'Sending…' });
        try {
            const res = await apiFetch('/api/settings/ntfy/test', { method: 'POST' });
            const data = await res.json();
            setNtfyTest(res.ok && data.ok
                ? { status: 'ok', message: data.message || 'Sent' }
                : { status: 'error', message: data.message || 'Send failed' });
        } catch {
            setNtfyTest({ status: 'error', message: 'Send failed' });
        }
    };

    const fetchStorage = async () => {
        try {
            const res = await apiFetch('/api/system/storage');
            if (res.ok) setStorage(await res.json());
        } catch (error) {
            console.error("Failed to fetch storage info", error);
        }
    };

    const handleDeleteAllRecordings = async () => {
        setDeleting(true);
        try {
            const res = await apiFetch('/api/history', { method: 'DELETE' });
            if (res.ok) {
                setConfirmDelete(false);
                onRecordingsDeleted?.();
                await fetchStorage();
            }
        } catch (error) {
            console.error("Failed to delete recordings", error);
        } finally {
            setDeleting(false);
        }
    };

    // The server waits a moment before rebooting so this reply gets back; the connection
    // overlay then covers the page until the Pi is back up.
    const handleReboot = async () => {
        setRebooting(true);
        setRebootError('');
        try {
            const res = await apiFetch('/api/system/reboot', { method: 'POST' });
            if (res.ok) {
                setConfirmReboot(false);
                setPower(p => (p ? { ...p, rebootPending: true } : p));
                return;
            }
            const body = await res.json().catch(() => null) as { message?: string } | null;
            setRebootError(body?.message || 'The server refused to reboot.');
        } catch {
            setRebootError('Could not reach the server.');
        } finally {
            setRebooting(false);
        }
    };

    const fetchSystemInfo = async () => {
        try {
            const res = await apiFetch('/api/system/info');
            if (res.ok) {
                const data = await res.json();
                setSystemInfo(data);
            }
        } catch (error) {
            console.error("Failed to fetch system info", error);
        }
    };

    const postSetting = (key: string, value: string) => () => apiFetch(`/api/settings/${key}`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(value) // Send plain string as JSON string
    });

    const handleToggle = (key: string, currentValue: string) => {
        const newValue = currentValue === 'true' ? 'false' : 'true';
        saver.save(key, newValue, postSetting(key, newValue));
    };

    /** Selects save at once; typed values once typing pauses (see {@link TypingDelayMs}). */
    const handleValueChange = (key: string, newValue: string, typed = false) =>
        saver.save(key, newValue, postSetting(key, newValue), typed ? TypingDelayMs : 0);

    /**
     * SDR tuning goes through the scanner endpoints rather than /api/settings, because the
     * device has to persist *and* apply the value — gain and ppm are baked into the rtl_sdr
     * arguments, so the server restarts an active capture to pick them up. Saved once typing
     * pauses, so typing "40" doesn't restart the capture at gain 4 first, and clamped to the
     * field's limits (the input's min/max only guide the spinner).
     */
    const handleSdrChange = (key: 'SdrGain' | 'SdrPpm', raw: string, typed = true) => {
        const value = parseFloat(raw);
        const [min, max] = key === 'SdrGain' ? [0, 50] : [-200, 200];
        const path = key === 'SdrGain' ? 'gain' : 'ppm';
        saver.save(key, raw, Number.isFinite(value)
            ? () => apiFetch(`/api/scanner/${path}`, {
                method: 'PUT',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({ value: Math.min(max, Math.max(min, value)) })
            })
            : null, typed ? TypingDelayMs : 0);
    };

    const currentPpm = parseFloat(settings['SdrPpm'] ?? '') || 0;

    const measured = calibration(scannerState, currentPpm);

    // Define known settings with friendly names
    const knownSettings: { key: string; label: string; description: string }[] = [
        { 
            key: 'EnableTranscription', 
            label: 'AI Transcription', 
            description: 'Enable Whisper AI to transcribe audio. High CPU usage on Pi.' 
        }
    ];

    // The pages, in the order the list shows them.
    const hasRadios = !!sdrs.radios && sdrs.radios.devices.length > 0;
    type Page = { id: SettingsSection; label: string; icon: React.ReactElement; group: 'Settings' | 'System' };
    const allPages: Page[] = [
        { id: 'audio', label: SETTINGS_PAGES.audio, icon: <GraphicEqIcon />, group: 'Settings' },
        { id: 'transcription', label: SETTINGS_PAGES.transcription, icon: <SubtitlesIcon />, group: 'Settings' },
        ...(hasSdr ? [{ id: 'radios' as const, label: hasRadios ? 'Radios' : SETTINGS_PAGES.radios, icon: <SettingsInputAntennaIcon />, group: 'Settings' as const }] : []),
        { id: 'notifications', label: SETTINGS_PAGES.notifications, icon: <NotificationsIcon />, group: 'Settings' },
        { id: 'calls', label: SETTINGS_PAGES.calls, icon: <CallIcon />, group: 'Settings' },
        { id: 'storage', label: SETTINGS_PAGES.storage, icon: <StorageIcon />, group: 'Settings' },
        { id: 'display', label: SETTINGS_PAGES.display, icon: <DashboardIcon />, group: 'Settings' },
        { id: 'update', label: SETTINGS_PAGES.update, icon: <SystemUpdateIcon />, group: 'System' },
        { id: 'diagnostics', label: SETTINGS_PAGES.diagnostics, icon: <BugReportIcon />, group: 'System' },
        { id: 'power', label: SETTINGS_PAGES.power, icon: <PowerSettingsNewIcon />, group: 'System' },
    ];
    const pages = allPages.filter(p => !isDesktopApp() || (p.id !== 'update' && p.id !== 'power'));
    const section: SettingsSection = updateBusy ? 'update'
        : pages.some(p => p.id === requested) ? requested : 'transcription';
    const current = pages.find(p => p.id === section)!;

    const selectSection = (next: SettingsSection) => {
        if (updateBusy) return;
        setOwnSection(next);
        onSectionChange?.(next);
    };

    const pageIcon = (p: typeof pages[number]) => (p.id === 'update' && updateAvailable
        ? <Badge variant="dot" color="warning">{p.icon}</Badge>
        : p.icon);

    const renderPage = (): React.ReactNode => {
        switch (section) {
            case 'display':
                return (
                    <Section>
                        <Row
                            label="Dashboard layout"
                            description="Ops packs channels, the call log, tone-outs and today's activity onto one screen. Classic is the original layout. Saved for this browser only."
                            control={
                                <SegmentedControl<DashboardLayout>
                                    aria-label="Dashboard layout"
                                    size="small"
                                    segments={[
                                        { value: 'ops', label: 'Ops', icon: <ViewQuiltIcon /> },
                                        { value: 'classic', label: 'Classic', icon: <ViewAgendaIcon /> },
                                    ]}
                                    value={dashboardLayout}
                                    onChange={setDashboardLayout}
                                />
                            }
                        />
                        <Row
                            label="Hide incomplete radio ID trails"
                            description="In call conversations, show the participant trail only when every radio has an alias. Saved for this browser only."
                            control={<Switch checked={hideIncompleteRadioIds} onChange={(_, checked) => setHideIncompleteRadioIds(checked)} inputProps={{ 'aria-label': 'Hide incomplete radio ID trails' }} />}
                        />
                    </Section>
                );
            case 'audio':
                return (
                    <Section>
                        <Row
                            label="Stereo layout"
                            description="Fast Scan orders channels by frequency. Spread places them across the stereo field. Alternate switches sides with each channel. Split sends the lower half left and the upper half right. Only live audio changes."
                            control={
                                <Select
                                    size="small"
                                    inputProps={{ 'aria-label': 'Stereo layout' }}
                                    value={settings['StereoLayout'] || 'spread'}
                                    onChange={(e) => handleValueChange('StereoLayout', e.target.value)}
                                >
                                    <MenuItem value="spread">Stereo spread</MenuItem>
                                    <MenuItem value="alternate">Alternate left/right</MenuItem>
                                    <MenuItem value="halves">Split by halves</MenuItem>
                                </Select>
                            }
                        />
                        <Row
                            label="NFM noise reduction"
                            description="Reduce static on narrowband FM channels. Applies to live audio, new recordings and their transcriptions. Start with Moderate. Aggressive may soften quiet speech."
                            control={
                                <Select
                                    size="small"
                                    inputProps={{ 'aria-label': 'NFM noise reduction' }}
                                    value={settings['NfmNoiseReduction'] || 'off'}
                                    onChange={(e) => handleValueChange('NfmNoiseReduction', e.target.value)}
                                >
                                    <MenuItem value="off">Off</MenuItem>
                                    <MenuItem value="light">Light</MenuItem>
                                    <MenuItem value="moderate">Moderate</MenuItem>
                                    <MenuItem value="aggressive">Aggressive</MenuItem>
                                </Select>
                            }
                        />
                    </Section>
                );
            case 'transcription':
                return (
                    <Section>
                        {knownSettings.map((setting) => (
                            <Row
                                key={setting.key}
                                label={setting.label}
                                description={setting.description}
                                control={
                                    <Switch
                                        checked={settings[setting.key] === 'true'}
                                        onChange={() => handleToggle(setting.key, settings[setting.key] || 'false')}
                                    />
                                }
                            />
                        ))}
                        {settings['EnableTranscription'] === 'true' && (
                            <>
                                <Row
                                    label="Backend"
                                    description="Transcribe on this device, or offload to a remote OpenScanner.WhisperServer."
                                    control={
                                        <Select
                                            size="small"
                                            variant="outlined"
                                            style={{ minWidth: 160 }}
                                            value={backend}
                                            onChange={(e) => handleValueChange('TranscriptionBackend', e.target.value)}
                                        >
                                            <MenuItem value="local">Local (this device)</MenuItem>
                                            <MenuItem value="remote">Remote server</MenuItem>
                                        </Select>
                                    }
                                />
                                {backend === 'local' ? (
                                    <>
                                        {modelFailed && (
                                            <Alert severity={parseModelStatus(modelStatus).problem?.severity} sx={{ my: 1 }}>
                                                {parseModelStatus(modelStatus).problem?.message}
                                            </Alert>
                                        )}
                                        <Row
                                            label="Model"
                                            description={(() => {
                                                const s = parseModelStatus(modelStatus);
                                                return s.text
                                                    ? `Larger models are more accurate but slower on a Pi. Status: ${s.text}`
                                                    : 'Larger models are more accurate but slower on a Pi. Downloaded automatically when changed.';
                                            })()}
                                            control={
                                                <Select
                                                    size="small"
                                                    variant="outlined"
                                                    style={{ minWidth: 260, maxWidth: '100%' }}
                                                    value={settings['TranscriptionModel'] || 'large-v3-turbo-q5_0'}
                                                    onChange={(e) => handleValueChange('TranscriptionModel', e.target.value)}
                                                >
                                                    {TRANSCRIPTION_MODELS.map((m) => (
                                                        <MenuItem key={m.value} value={m.value}>{m.label}</MenuItem>
                                                    ))}
                                                </Select>
                                            }
                                        />
                                        <Row
                                            label="Transcription Threads"
                                            description={`Number of recordings transcribed at once. With a large model, 1 is recommended (each run already uses all cores). CPU cores: ${systemInfo.CpuCores || 'Unknown'}`}
                                            control={
                                                <TextField
                                                    type="number"
                                                    size="small"
                                                    variant="outlined"
                                                    style={{ width: '80px', minWidth: '80px' }}
                                                    value={settings['TranscriptionThreads'] || ''}
                                                    inputProps={{ min: 1, max: 32 }}
                                                    onChange={(e) => handleValueChange('TranscriptionThreads', e.target.value, true)}
                                                />
                                            }
                                        />
                                        <Row
                                            label="Transcription Timeout"
                                            description="Give up on a call that takes longer than this to transcribe. Raise it if long calls on a slow device get no transcript. 30 to 3600, default 600."
                                            control={
                                                <NumberField
                                                    key={settings['TranscriptionTimeoutSeconds']}
                                                    label="Seconds"
                                                    ariaLabel="Transcription timeout in seconds"
                                                    value={Number(settings['TranscriptionTimeoutSeconds']) || 600}
                                                    min={30}
                                                    max={3600}
                                                    step={30}
                                                    onCommit={v => handleValueChange('TranscriptionTimeoutSeconds', String(Math.round(v)))}
                                                />
                                            }
                                        />
                                    </>
                                ) : (
                                    <>
                                        <Row
                                            label="Server URL"
                                            description={
                                                remoteHealth.status === 'ok' ? `✓ ${remoteHealth.message}`
                                                : remoteHealth.status === 'error' ? `✗ ${remoteHealth.message}`
                                                : 'Address of the WhisperServer, e.g. http://192.168.1.100:8090'
                                            }
                                            control={
                                                <Box sx={{ display: 'flex', gap: 1, alignItems: 'center' }}>
                                                    <TextField
                                                        size="small"
                                                        variant="outlined"
                                                        placeholder="http://192.168.1.100:8090"
                                                        style={{ width: '240px' }}
                                                        value={remoteUrl}
                                                        onChange={(e) => handleValueChange('RemoteTranscriptionUrl', e.target.value, true)}
                                                    />
                                                    <Button
                                                        size="small"
                                                        variant="outlined"
                                                        onClick={testRemoteServer}
                                                        disabled={!remoteUrl || remoteHealth.status === 'testing'}
                                                    >
                                                        {remoteHealth.status === 'testing' ? '…' : 'Test'}
                                                    </Button>
                                                </Box>
                                            }
                                        />
                                        <Row
                                            label="Model"
                                            description={
                                                remoteModels.length > 0
                                                    ? 'Models installed on the remote server.'
                                                    : 'Enter a reachable server URL to load its available models.'
                                            }
                                            control={
                                                <Select
                                                    size="small"
                                                    variant="outlined"
                                                    displayEmpty
                                                    style={{ minWidth: 260, maxWidth: '100%' }}
                                                    value={settings['RemoteTranscriptionModel'] || ''}
                                                    onChange={(e) => handleValueChange('RemoteTranscriptionModel', e.target.value)}
                                                    disabled={remoteModels.length === 0}
                                                >
                                                    <MenuItem value="" disabled>
                                                        {remoteModels.length === 0 ? 'No models loaded' : 'Select a model'}
                                                    </MenuItem>
                                                    {remoteModels.map((m) => (
                                                        <MenuItem key={m.id} value={m.id}>{m.label}</MenuItem>
                                                    ))}
                                                </Select>
                                            }
                                        />
                                        <Row
                                            label="Transcription Timeout"
                                            description="Give up on a call when the remote server takes longer than this to answer. 30 to 3600, default 120."
                                            control={
                                                <NumberField
                                                    key={settings['RemoteTranscriptionTimeoutSeconds']}
                                                    label="Seconds"
                                                    ariaLabel="Transcription timeout in seconds"
                                                    value={Number(settings['RemoteTranscriptionTimeoutSeconds']) || 120}
                                                    min={30}
                                                    max={3600}
                                                    step={30}
                                                    onCommit={v => handleValueChange('RemoteTranscriptionTimeoutSeconds', String(Math.round(v)))}
                                                />
                                            }
                                        />
                                        {aiSupported && (
                                            <>
                                                <Row
                                                    label="AI call analysis"
                                                    description="Send each transcript to the remote server to pick out the call type, a summary and the incident location. Powers the live call map."
                                                    control={
                                                        <Switch
                                                            checked={aiEnabled}
                                                            inputProps={{ 'aria-label': 'AI call analysis' }}
                                                            onChange={() => handleToggle('AiFeaturesEnabled', settings['AiFeaturesEnabled'] || 'false')}
                                                        />
                                                    }
                                                />
                                                {aiEnabled && (<>
                                                    <Row
                                                        label="History calls"
                                                        description="Earlier calls on the channel sent with each call, so the AI can tell a follow-up from a new incident. More calls help it link them but make each answer slower. Never more than the AI server's own limit (History calls on its LLM page). Default 10."
                                                        control={
                                                            <TextField
                                                                type="number"
                                                                size="small"
                                                                variant="outlined"
                                                                style={{ width: '80px', minWidth: '80px' }}
                                                                value={settings['AiHistoryCalls'] || ''}
                                                                placeholder="10"
                                                                inputProps={{ min: 1, max: 50, 'aria-label': 'History calls' }}
                                                                onChange={(e) => handleValueChange('AiHistoryCalls', e.target.value, true)}
                                                            />
                                                        }
                                                    />
                                                    <Row
                                                        label="Analyze history"
                                                        description={
                                                            aiBackfill?.running
                                                                ? `Analyzing ${aiBackfill.processed} / ${aiBackfill.total}…`
                                                                : aiBackfill?.message || 'Analyze calls transcribed before AI analysis was on, so they appear on the map.'
                                                        }
                                                        control={
                                                            <Box sx={{ display: 'flex', gap: 1, alignItems: 'center' }}>
                                                                <Select
                                                                    size="small"
                                                                    variant="outlined"
                                                                    value={aiBackfillRange}
                                                                    disabled={aiBackfill?.running}
                                                                    inputProps={{ 'aria-label': 'History range to analyze' }}
                                                                    onChange={(e) => setAiBackfillRange(e.target.value)}
                                                                >
                                                                    <MenuItem value="1">Last day</MenuItem>
                                                                    <MenuItem value="2">Last 2 days</MenuItem>
                                                                    <MenuItem value="7">Last week</MenuItem>
                                                                    <MenuItem value="30">Last 30 days</MenuItem>
                                                                    <MenuItem value="all">All history</MenuItem>
                                                                </Select>
                                                                <Button
                                                                    size="small"
                                                                    variant="outlined"
                                                                    color={aiBackfill?.running ? 'inherit' : 'primary'}
                                                                    onClick={() => controlAiBackfill(aiBackfill?.running ? 'stop' : 'start')}
                                                                >
                                                                    {aiBackfill?.running ? 'Stop' : 'Start'}
                                                                </Button>
                                                            </Box>
                                                        }
                                                    />
                                                </>)}
                                                {aiBackfill?.running && aiBackfill.total > 0 && (
                                                    <LinearProgress variant="determinate" value={(aiBackfill.processed / aiBackfill.total) * 100} sx={{ mb: 1 }} />
                                                )}
                                            </>
                                        )}
                                    </>
                                )}
                            </>
                        )}
                    </Section>
                );
            case 'radios':
                return (
                    <>
                        {sdrs.radios && sdrs.radios.devices.length > 0 ? (
                            <Section>
                                <RadiosSection
                                    radios={sdrs.radios}
                                    error={sdrs.error}
                                    scannerState={scannerState}
                                    onSetMode={sdrs.setMode}
                                    onUpdate={sdrs.updateRadio}
                                    onForget={sdrs.forgetRadio}
                                    onRescan={sdrs.rescan}
                                />
                            </Section>
                        ) : (
                        // No dongle has been listed (none plugged in, or rtl_test is missing):
                        // the scanner runs on the default device with these global settings.
                        <Section>
                            <Row
                                label="Tuner Gain"
                                description="Start with Automatic. Use Manual to bring up weak signals, or to turn the gain down if a strong transmitter nearby overloads the SDR."
                                control={
                                    <GainControl label="Tuner gain" hideLabel max={50}
                                        value={parseFloat(settings['SdrGain'] ?? '') || 0}
                                        onCommit={gain => handleSdrChange('SdrGain', String(gain), false)} />
                                }
                            />
                            <Row
                                label="Frequency Correction"
                                description={
                                    measured
                                        ? `Measured on ${measured.label}: ${(measured.offsetHz / 1000).toFixed(2)} kHz off, about ${String(measured.ppm)} ppm. Apply only for a known accurate transmitter.`
                                        : 'Crystal error in ppm. Dongles without a TCXO are commonly 20–60 ppm off, which at VHF is several kHz — enough to push a narrowband channel out of the passband and break digital decoding. A suggestion appears after enough stable FastScan readings.'
                                }
                                control={
                                    <Box sx={{ display: 'flex', gap: 1, alignItems: 'center' }}>
                                        {measured && (
                                            <Button
                                                size="small"
                                                variant="outlined"
                                                onClick={() => handleSdrChange('SdrPpm', String(measured.ppm), false)}
                                            >
                                                Apply
                                            </Button>
                                        )}
                                        <TextField
                                            type="number"
                                            size="small"
                                            variant="outlined"
                                            style={{ width: '90px', minWidth: '90px' }}
                                            value={settings['SdrPpm'] ?? ''}
                                            placeholder="0"
                                            inputProps={{ min: -200, max: 200, step: 0.1 }}
                                            onChange={(e) => handleSdrChange('SdrPpm', e.target.value)}
                                        />
                                    </Box>
                                }
                            />
                        </Section>
                        )}
                    </>
                );
            case 'notifications':
                return (
                    <Section>
                        <Row
                            label="Push tone-outs via ntfy"
                            description="Send a phone notification for each fire tone-out, with the dispatch transcript as the message."
                            control={
                                <Switch
                                    checked={settings['NtfyEnabled'] === 'true'}
                                    onChange={() => handleToggle('NtfyEnabled', settings['NtfyEnabled'] || 'false')}
                                />
                            }
                        />
                        <Row
                            label="Server URL"
                            description="Leave blank to use the public ntfy.sh server."
                            control={
                                <TextField
                                    size="small"
                                    variant="outlined"
                                    placeholder="https://ntfy.sh"
                                    style={{ width: '240px' }}
                                    value={settings['NtfyServerUrl'] || ''}
                                    onChange={(e) => handleValueChange('NtfyServerUrl', e.target.value, true)}
                                />
                            }
                        />
                        <Row
                            label="Topic"
                            description="Subscribe to this topic in the ntfy app. ntfy.sh topics are public, so pick a hard-to-guess name."
                            control={
                                <TextField
                                    size="small"
                                    variant="outlined"
                                    placeholder="e.g. station1-tones-x7q2"
                                    style={{ width: '240px' }}
                                    value={settings['NtfyTopic'] || ''}
                                    onChange={(e) => handleValueChange('NtfyTopic', e.target.value, true)}
                                />
                            }
                        />
                        <Row
                            label="OpenScanner Address"
                            description="Tapping a notification opens its call at this address, so your phone must be able to reach it. Leave blank for no link."
                            control={
                                <Box sx={{ display: 'flex', gap: 1, alignItems: 'center' }}>
                                    <TextField
                                        size="small"
                                        variant="outlined"
                                        placeholder="http://scanner.local"
                                        style={{ width: '200px' }}
                                        value={settings['NtfyClickUrl'] || ''}
                                        onChange={(e) => handleValueChange('NtfyClickUrl', e.target.value, true)}
                                    />
                                    <Button
                                        size="small"
                                        variant="outlined"
                                        onClick={() => handleValueChange('NtfyClickUrl', window.location.origin)}
                                        disabled={settings['NtfyClickUrl'] === window.location.origin}
                                    >
                                        Use current
                                    </Button>
                                </Box>
                            }
                        />
                        <Row
                            label="Access Token"
                            description={
                                ntfyTest.status === 'ok' ? `✓ ${ntfyTest.message}`
                                : ntfyTest.status === 'error' ? `✗ ${ntfyTest.message}`
                                : 'Optional, for protected topics or self-hosted servers.'
                            }
                            control={
                                <Box sx={{ display: 'flex', gap: 1, alignItems: 'center' }}>
                                    <TextField
                                        size="small"
                                        variant="outlined"
                                        type="password"
                                        placeholder="tk_…"
                                        style={{ width: '160px' }}
                                        value={settings['NtfyToken'] || ''}
                                        onChange={(e) => handleValueChange('NtfyToken', e.target.value, true)}
                                    />
                                    <Button
                                        size="small"
                                        variant="outlined"
                                        onClick={sendNtfyTest}
                                        disabled={!settings['NtfyTopic'] || ntfyTest.status === 'testing'}
                                    >
                                        {ntfyTest.status === 'testing' ? '…' : 'Send test'}
                                    </Button>
                                </Box>
                            }
                        />
                    </Section>
                );
            case 'calls':
                return (
                    <Section>
                        <Row
                            label="Default 10-code state"
                            description="Point at a 10-code in a transcript to see its meaning. A channel uses the codes of its own state; this one applies to channels without a state."
                            control={
                                <Select
                                    size="small"
                                    displayEmpty
                                    inputProps={{ 'aria-label': 'Default 10-code state' }}
                                    value={settings[TEN_CODE_STATE_SETTING] ?? ''}
                                    onChange={(e) => handleValueChange(TEN_CODE_STATE_SETTING, e.target.value)}
                                >
                                    <MenuItem value="">None (common codes)</MenuItem>
                                    {Object.entries(US_STATES).map(([code, name]) => <MenuItem key={code} value={code}>{name}</MenuItem>)}
                                </Select>
                            }
                        />
                        <Row
                            label="Calls in the list"
                            description="How many recent calls the call list keeps before you load older ones. More rows make the page slower on a phone or a Pi. Applies when the page is next loaded. Default 100."
                            control={
                                <TextField
                                    type="number"
                                    size="small"
                                    variant="outlined"
                                    style={{ width: '90px', minWidth: '90px' }}
                                    value={settings['CallListLength'] || ''}
                                    placeholder="100"
                                    inputProps={{ min: 25, max: 500, 'aria-label': 'Calls in the list' }}
                                    onChange={(e) => handleValueChange('CallListLength', e.target.value, true)}
                                />
                            }
                        />
                        {onOpenTenCodes && (
                            <Row
                                label="10-code meanings"
                                description="Correct, add or hide codes for each state."
                                control={<Button size="small" variant="outlined" aria-label="Edit 10-codes" onClick={openTool(onOpenTenCodes)}>Edit</Button>}
                            />
                        )}
                        <Row
                            label="PowerDMS department"
                            description="Links each day in the history to your department's public daily log. Enter the name in its PowerDMS address, or leave blank."
                            control={
                                <TextField
                                    size="small"
                                    variant="outlined"
                                    placeholder="e.g. mytown-pd"
                                    style={{ width: '180px' }}
                                    inputProps={{ 'aria-label': 'PowerDMS department' }}
                                    value={settings['PowerDmsDepartment'] || ''}
                                    onChange={(e) => handleValueChange('PowerDmsDepartment', e.target.value, true)}
                                />
                            }
                        />
                    </Section>
                );
            case 'storage':
                return (
                    <>
                        <Section>
                            {storage ? (
                                <Box>
                                    {storage.diskTotalBytes > 0 && (
                                        <Box sx={{ mb: 1.5 }}>
                                            <Box display="flex" justifyContent="space-between">
                                                <Typography variant="caption" color="text.secondary">Disk used</Typography>
                                                <Typography variant="caption" color="text.secondary">
                                                    {formatBytes(storage.diskTotalBytes - storage.diskFreeBytes)} / {formatBytes(storage.diskTotalBytes)}
                                                    {' '}({formatBytes(storage.diskFreeBytes)} free)
                                                </Typography>
                                            </Box>
                                            <LinearProgress
                                                variant="determinate"
                                                value={Math.min(100, ((storage.diskTotalBytes - storage.diskFreeBytes) / storage.diskTotalBytes) * 100)}
                                                sx={{ mt: 0.5, height: 6, borderRadius: 3 }}
                                            />
                                        </Box>
                                    )}
                                    <Box display="flex" justifyContent="space-between" sx={{ mb: 0.5 }}>
                                        <Typography variant="body2" color="text.secondary">Recordings ({storage.recordingsCount})</Typography>
                                        <Typography variant="body2">{formatBytes(storage.recordingsBytes)}</Typography>
                                    </Box>
                                    <Box display="flex" justifyContent="space-between">
                                        <Typography variant="body2" color="text.secondary">Database</Typography>
                                        <Typography variant="body2">{formatBytes(storage.databaseBytes)}</Typography>
                                    </Box>
                                    <Button
                                        variant="outlined"
                                        color="error"
                                        size="small"
                                        fullWidth
                                        startIcon={<DeleteForeverIcon />}
                                        onClick={() => setConfirmDelete(true)}
                                        disabled={storage.recordingsCount === 0}
                                        sx={{ mt: 1.5 }}
                                    >
                                        Delete All Recordings
                                    </Button>
                                </Box>
                            ) : (
                                <Typography variant="caption" color="text.secondary">Loading…</Typography>
                            )}
                        </Section>
                        <Section>
                            <Row
                                label="Download transcripts"
                                description="Every transcribed transmission (time, channel, IDs and text) as a CSV file."
                                control={
                                    <Button
                                        size="small"
                                        variant="outlined"
                                        startIcon={<DownloadIcon />}
                                        component="a"
                                        href={`${apiBase()}/api/transcription/export`}
                                        download
                                        sx={{ whiteSpace: 'nowrap', flexShrink: 0 }}
                                    >
                                        Download
                                    </Button>
                                }
                            />
                            <Row
                                label="Download recordings"
                                description="Every recording's raw audio as a ZIP, with a CSV listing each file's time, channel, IDs and transcript. Can be large."
                                control={
                                    <Button
                                        size="small"
                                        variant="outlined"
                                        startIcon={<DownloadIcon />}
                                        component="a"
                                        href={`${apiBase()}/api/transcription/export/audio`}
                                        download
                                        sx={{ whiteSpace: 'nowrap', flexShrink: 0 }}
                                    >
                                        Download
                                    </Button>
                                }
                            />
                        </Section>
                    </>
                );
            case 'update':
                return (
                    <>
                        {(systemInfo.Version || systemInfo.Commit) && (
                            <Section>
                                {systemInfo.Version && <Row label="Software Version" control={<Typography variant="body2" color="text.secondary">{systemInfo.Version}</Typography>} />}
                                {systemInfo.Commit && (
                                    <Row
                                        label="Git Commit"
                                        control={<Typography variant="body2" color="text.secondary" sx={{ fontFamily: 'monospace', fontSize: '0.75rem' }}>{systemInfo.Commit}</Typography>}
                                    />
                                )}
                            </Section>
                        )}
                        <UpdatePanel
                            active={open}
                            onClose={onClose}
                            onBusyChange={setUpdateBusy}
                            log={updateLog}
                            state={updateState}
                            onSeed={onSeedUpdate}
                        />
                    </>
                );
            case 'diagnostics':
                return (
                    <>
                        {onOpenData && (
                            <Section>
                                {(['P25', 'DMR'] as const).map(protocol => (
                                    <Row key={protocol} label={protocol + ' Data'}
                                        description={protocol === 'P25'
                                            ? 'Packet reports, text, decoder errors and GPS fixes.'
                                            : 'Packet headers, responses and reported GPS positions.'}
                                        control={
                                            <Button size="small" variant="outlined" aria-label={'Open ' + protocol + ' Data'}
                                                onClick={openTool(() => onOpenData(protocol))}>Open</Button>
                                        }
                                    />
                                ))}
                            </Section>
                        )}
                        {onOpenRfDebug && (
                            <Section>
                                <Row
                                    label="RF Spectrum Debug"
                                    description="Live waterfall of the raw RF around a frequency. Scanning and decoding pause while it is open."
                                    control={
                                        <Button size="small" variant="outlined" startIcon={<MonitorIcon />} onClick={openTool(onOpenRfDebug)} sx={{ whiteSpace: 'nowrap', flexShrink: 0 }}>
                                            Open
                                        </Button>
                                    }
                                />
                            </Section>
                        )}
                        {onDownloadSupport && <SystemDebugPanel active={open} onDownloadSupport={onDownloadSupport} />}
                    </>
                );
            case 'power':
                return (
                    <Section>
                        {bootedAt != null && <UptimeRow bootedAt={bootedAt} />}
                        <Row
                            label="Reboot"
                            description={
                                power === undefined
                                    ? 'Checking whether this device can be rebooted…'
                                    : power?.rebootPending
                                    ? 'Rebooting… The page reconnects once it is back up, usually within a minute or two.'
                                    : power?.canReboot
                                        ? 'Restart the whole device. Scanning and live audio stop until it is back up.'
                                        : (power?.reason || 'Rebooting is not available on this server.')
                            }
                            control={
                                <Button
                                    size="small"
                                    variant="outlined"
                                    color="warning"
                                    startIcon={<RestartAltIcon />}
                                    onClick={() => { setRebootError(''); setConfirmReboot(true); }}
                                    disabled={!power?.canReboot || power.rebootPending}
                                    sx={{ whiteSpace: 'nowrap', flexShrink: 0 }}
                                >
                                    Reboot
                                </Button>
                            }
                        />
                    </Section>
                );
        }
    };

    const groups = (['Settings', 'System'] as const).map(g => ({ g, items: pages.filter(p => p.group === g) }));

    return (
        <FormDialog
            open={open}
            onClose={onClose}
            title="Settings"
            icon={<SettingsIcon />}
            maxWidth="lg"
            fullScreen={narrow}
            disableContentPadding
            disableClose={updateBusy}
            actions={<Button onClick={onClose} color="inherit" disabled={updateBusy}>Close</Button>}
        >
            <Box sx={{ display: 'flex', flexDirection: { xs: 'column', sm: 'row' }, height: { xs: '100%', sm: 'min(80vh, 760px)' } }}>
                {narrow ? (
                    <Tabs
                        value={section}
                        onChange={(_, v: SettingsSection) => selectSection(v)}
                        variant="scrollable"
                        scrollButtons="auto"
                        aria-label="Settings sections"
                        sx={{ borderBottom: '1px solid', borderColor: 'surface.border', flexShrink: 0 }}
                    >
                        {pages.map(p => (
                            <Tab key={p.id} value={p.id} label={p.label} disabled={updateBusy && p.id !== 'update'} />
                        ))}
                    </Tabs>
                ) : (
                    <Box
                        component="nav"
                        aria-label="Settings sections"
                        sx={{ width: 210, flexShrink: 0, borderRight: '1px solid', borderColor: 'surface.border', overflowY: 'auto', py: 1 }}
                    >
                        {groups.map(({ g, items }) => (
                            <List
                                key={g}
                                dense
                                disablePadding
                                subheader={<ListSubheader disableSticky sx={{ bgcolor: 'transparent', lineHeight: '32px', fontWeight: 700, letterSpacing: 0.5, textTransform: 'uppercase', fontSize: 11 }}>{g}</ListSubheader>}
                                sx={{ mb: 1 }}
                            >
                                {items.map(p => (
                                    <ListItemButton
                                        key={p.id}
                                        selected={p.id === section}
                                        aria-current={p.id === section ? 'page' : undefined}
                                        disabled={updateBusy && p.id !== 'update'}
                                        onClick={() => selectSection(p.id)}
                                        sx={{ mx: 1, borderRadius: 1.5 }}
                                    >
                                        <ListItemIcon sx={{ minWidth: 34, color: p.id === section ? 'primary.main' : 'text.secondary' }}>{pageIcon(p)}</ListItemIcon>
                                        <ListItemText primary={p.label} />
                                    </ListItemButton>
                                ))}
                            </List>
                        ))}
                    </Box>
                )}

                <Box sx={{ flexGrow: 1, minWidth: 0, overflowY: 'auto', p: { xs: 2, sm: 3 } }}>
                    <Typography variant="h6" component="h2" sx={{ fontWeight: 700, mb: 2 }}>{current.label}</Typography>
                    {loading ? (
                        <Box display="flex" justifyContent="center" p={4}>
                            <CircularProgress />
                        </Box>
                    ) : (
                        <Suspense fallback={<Box display="flex" justifyContent="center" p={4}><CircularProgress /></Box>}>
                            <FocusContext value={focus}>{renderPage()}</FocusContext>
                        </Suspense>
                    )}
                </Box>
            </Box>

            <FormDialog
                open={confirmDelete}
                onClose={() => !deleting && setConfirmDelete(false)}
                title="Delete All Recordings?"
                icon={<DeleteForeverIcon />}
                maxWidth="xs"
                disableClose={deleting}
                actions={
                    <>
                        <Button onClick={() => setConfirmDelete(false)} disabled={deleting} color="inherit">Cancel</Button>
                        <Button
                            color="error"
                            variant="contained"
                            onClick={handleDeleteAllRecordings}
                            disabled={deleting}
                            startIcon={deleting ? <CircularProgress size={16} color="inherit" /> : <DeleteForeverIcon />}
                        >
                            {deleting ? 'Deleting…' : 'Delete All'}
                        </Button>
                    </>
                }
            >
                <Typography variant="body2">
                    This permanently deletes all recorded audio files and their transmission
                    history{storage ? ` (${storage.recordingsCount} recording${storage.recordingsCount === 1 ? '' : 's'}, ${formatBytes(storage.recordingsBytes)})` : ''}.
                    This cannot be undone.
                </Typography>
            </FormDialog>

            <FormDialog
                open={confirmReboot}
                onClose={() => !rebooting && setConfirmReboot(false)}
                title="Reboot?"
                icon={<RestartAltIcon />}
                maxWidth="xs"
                disableClose={rebooting}
                actions={
                    <>
                        <Button onClick={() => setConfirmReboot(false)} disabled={rebooting} color="inherit">Cancel</Button>
                        <Button
                            color="warning"
                            variant="contained"
                            onClick={handleReboot}
                            disabled={rebooting}
                            startIcon={rebooting ? <CircularProgress size={16} color="inherit" /> : <RestartAltIcon />}
                        >
                            {rebooting ? 'Rebooting…' : 'Reboot'}
                        </Button>
                    </>
                }
            >
                <Typography variant="body2">
                    The device restarts now. Scanning, recording and live audio stop for everyone
                    until it is back up, usually within a minute or two.
                </Typography>
                {rebootError && (
                    <Typography variant="body2" color="error" sx={{ mt: 1.5 }}>{rebootError}</Typography>
                )}
            </FormDialog>

            <Snackbar open={saver.error != null} autoHideDuration={6000} onClose={saver.clearError}
                anchorOrigin={{ vertical: 'bottom', horizontal: 'center' }}>
                <Alert severity="error" onClose={saver.clearError} variant="filled">{saver.error}</Alert>
            </Snackbar>
        </FormDialog>
    );
};

// Memoized: the app re-renders on every scanner state update, which rarely changes these props.
export default memo(SettingsManager);
