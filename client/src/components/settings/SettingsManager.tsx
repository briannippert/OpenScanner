import React, { memo, useState, useEffect, useCallback, Suspense } from 'react';
import {
    Button, Box, CircularProgress, Typography, Snackbar, Alert,
    List, ListItemButton, ListItemIcon, ListItemText, ListSubheader, Tabs, Tab, Badge, useMediaQuery,
} from '@mui/material';
import { useTheme } from '@mui/material/styles';
import SettingsIcon from '@mui/icons-material/Settings';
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
import FormDialog from '../common/FormDialog';
import { apiFetch } from '../common/apiBase';
import type { ScannerState, UpdateState } from '../../types';
import { SETTINGS_PAGES, type SettingsFocus, type SettingsSection } from './settingsSections';
import { isDesktopApp } from '../../lib/desktop';
import { useRadios } from '../../hooks/useRadios';
import { FocusContext } from './focusContext';
import { useSettingSaver, TypingDelayMs } from './useSettingSaver';
import { useTranscriptionSettings } from './useTranscriptionSettings';
import { useNtfyTest } from './useNtfyTest';
import { useStorage } from './useStorage';
import { usePower } from './usePower';
import AudioPage from './pages/AudioPage';
import TranscriptionPage from './pages/TranscriptionPage';
import RadiosPage from './pages/RadiosPage';
import NotificationsPage from './pages/NotificationsPage';
import CallsPage from './pages/CallsPage';
import StoragePage from './pages/StoragePage';
import DeleteRecordingsDialog from './pages/DeleteRecordingsDialog';
import DisplayPage from './pages/DisplayPage';
import UpdatePage from './pages/UpdatePage';
import DiagnosticsPage from './pages/DiagnosticsPage';
import PowerPage from './pages/PowerPage';
import RebootDialog from './pages/RebootDialog';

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

const SettingsManager: React.FC<Props> = ({
    open, onClose, onRecordingsDeleted, scannerState, onOpenData, onOpenRfDebug, onOpenTenCodes, hasSdr = true,
    section: sectionProp, onSectionChange, focus = null, updateAvailable,
    updateLog = NO_LOG, updateState = 'idle', onSeedUpdate = noSeed, onDownloadSupport,
}) => {
    // RF Spectrum Debug is a dialog of its own, so leave Settings before opening it.
    const openTool = (openIt: () => void) => () => { onClose(); openIt(); };

    const theme = useTheme();
    const narrow = useMediaQuery(theme.breakpoints.down('sm'));
    const [ownSection, setOwnSection] = useState<SettingsSection>('transcription');
    const requested = sectionProp ?? ownSection;
    // While an update runs Settings stays open and on the Software Update page.
    const [updateBusy, setUpdateBusy] = useState(false);

    const [settings, setSettings] = useState<Record<string, string>>({});
    const saver = useSettingSaver(setSettings);

    const { merge: mergeSettings } = saver;
    const fetchSettings = useCallback(async () => {
        try {
            const res = await apiFetch('/api/settings');
            if (res.ok) {
                const data = await res.json();
                setSettings(prev => mergeSettings(prev, data));
            }
        } catch (error) {
            console.error("Failed to fetch settings", error);
        } finally {
            setLoaded(true);
        }
    }, [mergeSettings]);

    const [systemInfo, setSystemInfo] = useState<Record<string, string>>({});
    // Only the first load shows a spinner. Later ones, such as the polls during a model download, must not
    // take the page away from under someone using it.
    const [loaded, setLoaded] = useState(false);
    const storage = useStorage(onRecordingsDeleted);
    const power = usePower();
    const { fetchStorage } = storage;
    const { fetchPower } = power;
    const ntfy = useNtfyTest();
    const transcription = useTranscriptionSettings(open, settings, fetchSettings);
    const sdrs = useRadios(open);

    useEffect(() => {
        if (open) {
            fetchSettings();
            fetchSystemInfo();
            fetchStorage();
            fetchPower();
        }
    }, [open, fetchSettings, fetchStorage, fetchPower]);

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

    const values = { settings, handleToggle, handleValueChange };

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
            case 'display': return <DisplayPage ai={transcription.aiSupported && transcription.aiEnabled} />;
            case 'audio': return <AudioPage {...values} />;
            case 'transcription': return <TranscriptionPage {...values} transcription={transcription} systemInfo={systemInfo} />;
            case 'radios': return <RadiosPage settings={settings} sdrs={sdrs} scannerState={scannerState} handleSdrChange={handleSdrChange} />;
            case 'notifications': return <NotificationsPage {...values} {...ntfy} />;
            case 'calls': return <CallsPage {...values} onOpenTenCodes={onOpenTenCodes && openTool(onOpenTenCodes)} />;
            case 'storage': return <StoragePage storage={storage} />;
            case 'update': return (
                <UpdatePage open={open} onClose={onClose} systemInfo={systemInfo} setUpdateBusy={setUpdateBusy}
                    updateLog={updateLog} updateState={updateState} onSeedUpdate={onSeedUpdate} />
            );
            case 'diagnostics': return (
                <DiagnosticsPage open={open} onDownloadSupport={onDownloadSupport} onOpenRfDebug={onOpenRfDebug && openTool(onOpenRfDebug)}
                    onOpenData={onOpenData && (protocol => openTool(() => onOpenData(protocol))())} />
            );
            case 'power': return <PowerPage power={power} />;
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
                    {!loaded ? (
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

            <DeleteRecordingsDialog storage={storage} />
            <RebootDialog power={power} />

            <Snackbar open={saver.error != null} autoHideDuration={6000} onClose={saver.clearError}
                anchorOrigin={{ vertical: 'bottom', horizontal: 'center' }}>
                <Alert severity="error" onClose={saver.clearError} variant="filled">{saver.error}</Alert>
            </Snackbar>
        </FormDialog>
    );
};

// Memoized: the app re-renders on every scanner state update, which rarely changes these props.
export default memo(SettingsManager);
