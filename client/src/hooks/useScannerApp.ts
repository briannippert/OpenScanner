import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { useAudioPipeline } from './useAudioPipeline';
import { useScannerSocket } from './useScannerSocket';
import { useDialogs } from './useDialogs';
import { useTenCodes } from './useTenCodes';
import { preloadDialogs } from '../lazyDialogs';
import { apiJson } from '../components/common/apiBase';
import { sameFrequency } from '../lib/frequency';
import type { AiCapabilities, Channel, RadioEvent, UpdateStatus } from '../types';
import type { SettingsFocus, SettingsSection } from '../components/settings/settingsSections';
import { useMainPanel } from './useMainPanel';
import { useMonitor } from './useMonitor';
import { useSolo } from './useSolo';
import { soloKey } from '../lib/solo';
import { preMuteVolume, savePreMuteVolume, saveVolume } from '../lib/volume';
import { callFromUrl, clearCallFromUrl } from '../lib/callLink';
import { useReceiver } from './useReceiver';
import { radioConnected } from '../lib/receivers';
import { useAppView } from './useAppView';
import { useWakeLock } from './useWakeLock';
import { useCallQueue } from './useCallQueue';
import { useShortcuts } from './useShortcuts';

/**
 * Everything the scanner dashboard needs apart from its layout: the socket, the audio
 * pipeline, dialog state, and the commands built on them.
 */
export function useScannerApp() {
  const { view, openLiveOps, openMap, openIncidents, openReport, openData, openStats, callScope, openCalls, clearCallScope: dropCallScope } = useAppView();
  const [volume, setVolume] = useState<number>(() => {
    const saved = localStorage.getItem('scannerVolume');
    return saved !== null ? parseFloat(saved) : 1.0;
  });
  useEffect(() => saveVolume(volume), [volume]);
  const [isFullscreen, setIsFullscreen] = useState(false);
  const [highlightLog, setHighlightLog] = useState<{ id: string; seq: number } | null>(() => {
    const id = callFromUrl();
    return id ? { id, seq: 1 } : null;
  });
  useEffect(clearCallFromUrl, []);
  const [polledAvailable, setPolledAvailable] = useState(false);
  const [debugFreq, setDebugFreq] = useState<string>('155.500');
  const [debugGain, setDebugGain] = useState<number>(40);
  // Which SDR the debug sweep uses; empty for the first. The others keep scanning.
  const [debugDevice, setDebugDevice] = useState<string>('');

  const dialogs = useDialogs();
  const dialog = dialogs.handlers;

  // Which page of Settings is showing. Kept here so it survives closing Settings, and so
  // the UPDATE chip and the command palette can open Settings on a given page.
  const [settingsSection, setSection] = useState<SettingsSection>('transcription');
  // The setting to point out there, when Settings was opened from a search for it.
  const [settingsFocus, setSettingsFocus] = useState<SettingsFocus | null>(null);
  const setSettingsSection = useCallback((section: SettingsSection) => {
    setSection(section);
    setSettingsFocus(null);
  }, []);
  const openSettings = dialog.settings.open;
  const closeSettingsDialog = dialog.settings.close;
  const closeSettings = useCallback(() => {
    setSettingsFocus(null);
    closeSettingsDialog();
  }, [closeSettingsDialog]);
  const openSettingsAt = useCallback((section: SettingsSection, setting?: string) => {
    setSection(section);
    setSettingsFocus(setting ? { setting } : null);
    openSettings();
  }, [openSettings]);
  const openUpdate = useCallback(() => openSettingsAt('update'), [openSettingsAt]);
  const openSystemDebug = useCallback(() => openSettingsAt('diagnostics'), [openSettingsAt]);

  const scanner = useScannerSocket();
  const soloing = useSolo(scanner.channels);
  // The queue needs the player and the player tells the queue when a recording ends.
  const endedRef = useRef<((ok: boolean) => boolean) | null>(null);
  const onEnded = useCallback((ok: boolean) => endedRef.current?.(ok) ?? false, []);
  const audio = useAudioPipeline(volume, { solo: soloing.solo ? soloKey(soloing.solo) : null, onEnded });
  const queue = useCallQueue(audio.playRawAudio, audio.stop, audio.playingId);
  useEffect(() => { endedRef.current = queue.onEnded; }, [queue.onEnded]);
  // `scanner` is a new object every render, but these members are stable. Callbacks
  // below depend on them individually so that they stay stable too: the page
  // re-renders on every scanner state update, and an unstable callback would drag every
  // memoized child along with it.
  const {
    scannerState, sendCommand, handleSaveChannel, handleSkip, setCallLog, setErrorMsg,
    refreshAliasCandidates, refreshChannels,
  } = scanner;
  const manualHold = scannerState.manualHoldFrequency;
  const { monitoring, toggleMonitor } = useMonitor(setErrorMsg);
  const { receiver, changingZone, setZone } = useReceiver(radioConnected(scannerState), refreshChannels, setErrorMsg);

  // Fetch the dialog code once the page itself is up and idle.
  useEffect(() => {
    if (typeof window.requestIdleCallback === 'function') {
      const id = window.requestIdleCallback(preloadDialogs, { timeout: 5000 });
      return () => window.cancelIdleCallback(id);
    }
    const id = setTimeout(preloadDialogs, 2000);
    return () => clearTimeout(id);
  }, []);

  // The call map is offered only when AI call analysis is supported and on. Re-checked
  // whenever Settings closes, since that is where it gets switched on.
  const settingsOpen = dialogs.isOpen('settings');
  const tenCodes = useTenCodes(scanner.channels, settingsOpen, setErrorMsg);
  const [mapAvailable, setMapAvailable] = useState(false);
  useEffect(() => {
    if (settingsOpen) return;
    let cancelled = false;
    void apiJson<AiCapabilities>('/api/ai/capabilities').then(caps => {
      if (!cancelled) setMapAvailable(!!caps?.supported && caps.enabled);
    });
    return () => { cancelled = true; };
  }, [settingsOpen]);
  // The dashboard's main panel. When it only has incidents, opening a call or a slice of the calls
  // shows the call log until it is closed again.
  const [chosenPanel] = useMainPanel();
  const mainPanel = mapAvailable ? chosenPanel : 'calls';
  const [callsWanted, setCallsWanted] = useState(() => highlightLog !== null);
  const [lastChosen, setLastChosen] = useState(chosenPanel);
  if (chosenPanel !== lastChosen) {
    setLastChosen(chosenPanel);
    setCallsWanted(false);
  }
  const clearCallScope = useCallback(() => {
    setCallsWanted(true);
    dropCallScope();
  }, [dropCallScope]);
  const closeCalls = useCallback(() => {
    setCallsWanted(false);
    dropCallScope();
  }, [dropCallScope]);
  // Poll update availability for the ribbon indicator.
  useEffect(() => {
    let cancelled = false;
    const check = async () => {
      const s = await apiJson<UpdateStatus>('/api/update/status');
      if (!cancelled && s) setPolledAvailable(s.updateAvailable);
    };
    check();
    const id = setInterval(check, 120000);
    return () => { cancelled = true; clearInterval(id); };
  }, []);

  // Ribbon indicator: show when the poll or a live WS check reports an update,
  // hidden only while an update is actively running or just finished.
  const updateState = scanner.updateState;
  const updateAvailable = (updateState === 'available' || polledAvailable)
    && updateState !== 'updating' && updateState !== 'success';

  // Command palette: Ctrl/⌘-K toggles it from anywhere.
  const togglePalette = dialog.palette.toggle;
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if ((e.metaKey || e.ctrlKey) && e.key.toLowerCase() === 'k') {
        e.preventDefault();
        togglePalette();
      }
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [togglePalette]);

  // Fullscreen state tracking.
  useEffect(() => {
    const onChange = () => setIsFullscreen(!!document.fullscreenElement);
    document.addEventListener('fullscreenchange', onChange);
    return () => document.removeEventListener('fullscreenchange', onChange);
  }, []);

  const toggleFullscreen = useCallback(() => {
    if (!document.fullscreenElement) {
      document.documentElement.requestFullscreen().catch(err =>
        console.error(`Error enabling full-screen: ${err.message} (${err.name})`));
    } else {
      document.exitFullscreen().catch(err =>
        console.error(`Error exiting full-screen: ${err.message} (${err.name})`));
    }
  }, []);

  // Keep the screen awake while the scanner is active.
  useWakeLock(scannerState.status !== 'IDLE');

  const downloadSupportPackage = useCallback(() => {
    const link = document.createElement('a');
    link.href = '/api/support/package';
    link.setAttribute('download', '');
    document.body.appendChild(link);
    link.click();
    document.body.removeChild(link);
  }, []);

  const resumeScan = useCallback(() => { sendCommand('scan'); }, [sendCommand]);

  const tuneDebug = useCallback(() => {
    sendCommand('debug_spectrum', Number(debugFreq), debugGain, debugDevice || undefined);
  }, [sendCommand, debugFreq, debugGain, debugDevice]);

  const openRfDebug = dialog.rfDebug.open;
  const closeRfDebug = dialog.rfDebug.close;
  const openDebug = useCallback(() => {
    openRfDebug();
    tuneDebug();
  }, [openRfDebug, tuneDebug]);

  const isDebugging = scannerState.status === 'DEBUG';
  const closeDebug = useCallback(() => {
    if (isDebugging) sendCommand('scan');
    closeRfDebug();
  }, [sendCommand, isDebugging, closeRfDebug]);

  // Hold/resume a channel from the grid.
  const handleHold = useCallback(async (ch: Channel) => {
    if (window.audioCtx && window.audioCtx.state === 'suspended') window.audioCtx.resume();
    if (sameFrequency(manualHold, ch.frequency)) {
      sendCommand('scan');
    } else {
      if (ch.avoid) await handleSaveChannel({ ...ch, avoid: false });
      sendCommand('hold', ch.frequency);
    }
  }, [manualHold, sendCommand, handleSaveChannel]);

  const handleToggleAvoid = useCallback(async (ch: Channel) => {
    const newAvoid = !ch.avoid;
    await handleSaveChannel({ ...ch, avoid: newAvoid });
    // Stop holding a channel we've just started avoiding.
    if (newAvoid && sameFrequency(manualHold, ch.frequency)) {
      sendCommand('scan');
    }
  }, [manualHold, sendCommand, handleSaveChannel]);

  // Skip and hold act on the channel the dashboard shows as receiving. They read it through a ref: it changes
  // constantly while scanning, and the callbacks go to the (memoized) command palette. A wideband scan has no
  // current frequency of its own, only its active channels.
  const onAir = scannerState.parallelChannels?.find(p => p.isActive)?.channel;
  const onAirRef = useRef({ channel: onAir, frequency: scannerState.currentFrequency });
  useEffect(() => { onAirRef.current = { channel: onAir, frequency: onAir?.frequency ?? scannerState.currentFrequency }; });
  const skipCurrent = useCallback(() => handleSkip(onAirRef.current.frequency), [handleSkip]);

  // Hold whatever is tuned right now, or resume scanning if something is already held.
  const holdCurrent = useCallback(() => {
    if (manualHold !== undefined && manualHold !== null) {
      sendCommand('scan');
    } else if (onAirRef.current.channel) {
      void handleHold(onAirRef.current.channel);
    } else if (onAirRef.current.frequency) {
      sendCommand('hold', onAirRef.current.frequency);
    }
  }, [manualHold, sendCommand, handleHold]);

  // Mute remembers the level to come back to, across reloads too (volume itself is persisted).
  const toggleMute = useCallback(() => {
    if (volume > 0) {
      savePreMuteVolume(volume);
      setVolume(0);
      return;
    }
    setVolume(preMuteVolume());
  }, [volume]);

  // The other pages have players and controls of their own.
  const live = view === 'live';
  useShortcuts({
    help: dialog.shortcuts.open,
    ...(live && {
      hold: holdCurrent, skip: skipCurrent, mute: toggleMute,
      pause: audio.togglePause, next: queue.playNext, previous: queue.playPrevious,
    }),
  });

  const handleEventClick = useCallback((e: RadioEvent) => {
    const id = e.transmissionId;
    if (!id) return;
    setCallsWanted(true);
    setHighlightLog(h => ({ id, seq: (h?.seq ?? 0) + 1 }));
  }, []);

  const openTransmission = useCallback((id: string) => {
    openLiveOps();
    setCallsWanted(true);
    setHighlightLog(h => ({ id, seq: (h?.seq ?? 0) + 1 }));
  }, [openLiveOps]);

  const clearCallLog = useCallback(() => setCallLog([]), [setCallLog]);
  const loadAliasCandidates = useCallback(() => refreshAliasCandidates(7), [refreshAliasCandidates]);
  const dismissError = useCallback(() => setErrorMsg(null), [setErrorMsg]);

  const player = {
    volume,
    act: (action: 'volume' | 'resume') => {
      if (action === 'volume') setVolume(0.5);
      else resumeScan();
    },
  };

  const showAudioPrompt = !audio.isAudioInitialized &&
    (scannerState.status === 'RECEIVING' || scannerState.status === 'MONITORING');

  // Recording ids referenced by fire tone-out events (drives the Tone-outs filter).
  const toneOutIds = useMemo(
    () => new Set(scanner.radioEvents.filter(e => e.type === 'TONE_OUT' && e.transmissionId).map(e => e.transmissionId!)),
    [scanner.radioEvents],
  );

  // Recording id → transcription for the fire tone-out event log. Value is null
  // while the recording is present but its transcription hasn't streamed in yet,
  // so EventLog can show a "Transcribing…" placeholder until it arrives.
  const eventTranscriptions = useMemo(() => {
    const map = new Map<string, string | null>();
    for (const log of scanner.callLog) map.set(log.id, log.transcription ?? null);
    return map;
  }, [scanner.callLog]);

  return {
    volume, setVolume, toggleMute,
    isFullscreen, toggleFullscreen,
    // Held back until the channels are in: on a phone they can sit above the log, and their
    // arrival would push a call opened from a link back out of view.
    highlightLog: scanner.channelsLoaded ? highlightLog : null,
    debugFreq, setDebugFreq, debugGain, setDebugGain, debugDevice, setDebugDevice,
    dialogs, dialog,
    settingsSection, setSettingsSection, settingsFocus, openSettingsAt, closeSettings, openUpdate, openSystemDebug,
    audio, queue, soloing, scanner, scannerState, manualHold, tenCodes,
    mapAvailable, view, openLiveOps, openMap, openIncidents, openReport, openData, openStats, openTransmission,
    callScope, openCalls, clearCallScope,
    mainPanel, callsOpened: callsWanted || callScope !== null, closeCalls,
    updateAvailable,
    downloadSupportPackage,
    resumeScan, tuneDebug, openDebug: receiver.hasSdr ? openDebug : undefined, closeDebug,
    handleHold, handleToggleAvoid, skipCurrent, holdCurrent,
    monitoring, toggleMonitor: receiver.hasSdr ? toggleMonitor : undefined,
    receiver, changingZone, setZone,
    handleEventClick, clearCallLog, loadAliasCandidates, dismissError,
    showAudioPrompt, player, toneOutIds, eventTranscriptions,
  };
}

export type ScannerApp = ReturnType<typeof useScannerApp>;
