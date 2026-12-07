import { useCallback, useEffect, useMemo, useState } from 'react';
import { Box, Button, CssBaseline, Snackbar, Alert, Tab, Tabs, ThemeProvider, Typography } from '@mui/material';
import PauseIcon from '@mui/icons-material/Pause';
import PlayArrowIcon from '@mui/icons-material/PlayArrow';
import SkipNextIcon from '@mui/icons-material/SkipNext';
import SportsEsportsIcon from '@mui/icons-material/SportsEsports';
import ScannerDisplay from '../components/ScannerDisplay';
import EventLog from '../components/EventLog';
import TransmissionLog from '../components/TransmissionLog';
import NowPlayingBar from '../components/NowPlayingBar';
import ConnectionOverlay from '../components/ConnectionOverlay';
import AppDialogs from '../components/AppDialogs';
import SegmentedControl from '../components/common/SegmentedControl';
import DeckTopBar from '../deck/DeckTopBar';
import ZonePicker from '../components/ZonePicker';
import DeckChannelGrid from '../deck/DeckChannelGrid';
import DeckCallList from '../deck/DeckCallList';
import DeckMenu, { type DeckMenuItem } from '../deck/DeckMenu';
import { MENU_ICONS } from '../deck/menuIcons';
import ButtonHints, { type Hint } from '../deck/ButtonHints';
import { useScannerApp } from '../hooks/useScannerApp';
import { useGamepad, type PadButton } from '../hooks/useGamepad';
import { activateFocused, dismissTopmost, hasOpenModal, moveFocus, navigate, ownsArrowKey, type Direction } from '../deck/spatialNav';
import { createDeckTheme } from '../theme/theme';

const deckTheme = createDeckTheme();

const TABS = ['scan', 'channels', 'log', 'events'] as const;
type DeckTab = typeof TABS[number];
const TAB_LABEL: Record<DeckTab, string> = { scan: 'Scanner', channels: 'Channels', log: 'Log', events: 'Events' };

const ARROWS: Record<string, Direction> = { ArrowUp: 'up', ArrowDown: 'down', ArrowLeft: 'left', ArrowRight: 'right' };

/**
 * The Steam Deck page (/deck): the dashboard laid out for a 1280x800 handheld, driven
 * by touch or the controller. Same data and dialogs as the desktop dashboard (via
 * useScannerApp); only the layout and input differ.
 */
export default function DeckPage() {
  const app = useScannerApp();
  const { audio, scanner, scannerState, dialog, manualHold } = app;
  const [tab, setTab] = useState<DeckTab>('scan');
  const [menuOpen, setMenuOpen] = useState(false);
  const [logView, setLogView] = useState<'live' | 'full'>('live');
  const started = audio.isAudioInitialized;

  const cycleTab = useCallback((step: number) => {
    setTab(t => TABS[(TABS.indexOf(t) + step + TABS.length) % TABS.length]);
  }, []);

  const { volume, setVolume, holdCurrent, skipCurrent } = app;
  const nudgeVolume = useCallback((delta: number) => {
    setVolume(Math.min(1, Math.max(0, Math.round((volume + delta) * 20) / 20)));
  }, [volume, setVolume]);

  const back = useCallback(() => {
    if (menuOpen) setMenuOpen(false);
    else if (!dismissTopmost() && tab !== 'scan') setTab('scan');
  }, [menuOpen, tab]);

  const onButton = useCallback((b: PadButton) => {
    if (!started) {
      // Any button starts the audio (the kiosk browser allows autoplay; see deck-launch.sh).
      void audio.initAudio();
      return;
    }
    const modal = menuOpen || hasOpenModal();
    switch (b) {
      case 'up': case 'down': case 'left': case 'right': navigate(b); break;
      case 'a': activateFocused(); break;
      case 'b': back(); break;
      case 'x': if (!modal) holdCurrent(); break;
      case 'y': if (!modal) skipCurrent(); break;
      case 'lb': if (!modal) cycleTab(-1); break;
      case 'rb': if (!modal) cycleTab(1); break;
      case 'lt': nudgeVolume(-0.05); break;
      case 'rt': nudgeVolume(0.05); break;
      case 'menu': setMenuOpen(o => !o); break;
      case 'view': if (audio.nowPlaying) audio.togglePause(); else if (!modal) dialog.palette.toggle(); break;
    }
  }, [started, audio, menuOpen, back, holdCurrent, skipCurrent, cycleTab, nudgeVolume, dialog.palette]);
  useGamepad(onButton);

  // Keyboard: Steam's default "web browser" controller layout sends the D-pad as arrow
  // keys and A/B as Enter/Escape, so the page works even without the Gamepad layout.
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      const dir = ARROWS[e.key];
      if (dir && !e.altKey && !e.ctrlKey && !e.metaKey) {
        if (ownsArrowKey(document.activeElement, dir)) return;
        e.preventDefault();
        moveFocus(dir);
      } else if (e.key === 'Escape' && !hasOpenModal() && !menuOpen) {
        setTab('scan');
      } else if ((e.key === 'PageUp' || e.key === 'PageDown') && !hasOpenModal()) {
        e.preventDefault();
        cycleTab(e.key === 'PageUp' ? -1 : 1);
      }
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [menuOpen, cycleTab]);

  // The Deck page lives in a kiosk window; there is nothing to scroll the body for.
  useEffect(() => {
    document.title = 'OpenScanner — Deck';
  }, []);

  const menuItems = useMemo<DeckMenuItem[]>(() => {
    const items: DeckMenuItem[] = [
      { key: 'settings', label: 'Settings', icon: MENU_ICONS.settings, onSelect: dialog.settings.open },
      { key: 'channels', label: 'Manage channels', icon: MENU_ICONS.channels, onSelect: dialog.channels.open },
      { key: 'fireTones', label: 'Fire tones', icon: MENU_ICONS.fireTones, onSelect: dialog.fireTones.open },
      { key: 'aliases', label: 'Radio aliases', icon: MENU_ICONS.aliases, onSelect: dialog.aliases.open },
      { key: 'stats', label: 'Statistics', icon: MENU_ICONS.stats, onSelect: dialog.stats.open },
      { key: 'palette', label: 'Search channels & commands', icon: MENU_ICONS.palette, onSelect: dialog.palette.open, hint: 'View button' },
    ];
    if (app.mapAvailable) items.push({ key: 'map', label: 'Call map', icon: MENU_ICONS.map, onSelect: () => { window.location.href = '/map'; } });
    if (app.updateAvailable) items.push({ key: 'update', label: 'Update available', icon: MENU_ICONS.update, onSelect: app.openUpdate });
    items.push(
      { key: 'fullscreen', label: app.isFullscreen ? 'Exit full screen' : 'Full screen', icon: MENU_ICONS.fullscreen, onSelect: app.toggleFullscreen },
      { key: 'desktop', label: 'Desktop dashboard', icon: MENU_ICONS.desktop, onSelect: () => { window.location.href = '/'; } },
    );
    return items;
  }, [dialog, app.mapAvailable, app.updateAvailable, app.openUpdate, app.isFullscreen, app.toggleFullscreen]);

  const held = manualHold != null;
  const hints: Hint[] = menuOpen || hasOpenModal()
    ? [{ button: 'A', label: 'Select' }, { button: 'B', label: 'Back' }]
    : [
      { button: 'LB/RB', label: 'Tabs' },
      { button: 'A', label: 'Select' },
      { button: 'X', label: held ? 'Resume scan' : 'Hold' },
      { button: 'Y', label: 'Skip' },
      { button: 'LT/RT', label: 'Volume' },
      { button: '☰', label: 'Menu' },
    ];

  return (
    <ThemeProvider theme={deckTheme}>
      <CssBaseline />
      <Box sx={{ display: 'flex', flexDirection: 'column', height: '100vh', width: '100vw', overflow: 'hidden', bgcolor: 'background.default', position: 'relative' }}>
        <ConnectionOverlay isConnected={scanner.isConnected} hasConnected={scanner.hasConnected} reconnectAt={scanner.reconnectAt} />

        <DeckTopBar
          state={scannerState}
          volume={volume}
          onVolumeChange={setVolume}
          updateAvailable={app.updateAvailable}
          onOpenMenu={() => setMenuOpen(true)}
        />

        <Tabs
          value={tab}
          onChange={(_, v: DeckTab) => setTab(v)}
          selectionFollowsFocus
          variant="fullWidth"
          sx={{ flexShrink: 0, borderBottom: '1px solid', borderColor: 'surface.border', bgcolor: 'surface.surface' }}
        >
          {TABS.map(t => (
            <Tab
              key={t}
              value={t}
              label={t === 'events' && scanner.radioEvents.length ? `${TAB_LABEL[t]} (${scanner.radioEvents.length})` : TAB_LABEL[t]}
            />
          ))}
        </Tabs>

        <Box component="main" sx={{ flex: 1, minHeight: 0, p: 2, overflow: 'hidden' }}>
          {tab === 'scan' && (
            <Box sx={{ height: '100%', display: 'grid', gridTemplateColumns: '3fr 2fr', gap: 2, minHeight: 0 }}>
              <Box sx={{ minHeight: 0, overflow: 'hidden', '& > *': { height: '100%' } }}>
                <ScannerDisplay
                  state={scannerState}
                  analyser={audio.audioAnalyser}
                  channels={scanner.channels}
                  onScan={scanner.handleSkip}
                  nameFor={scanner.nameFor}
                />
              </Box>
              <Box sx={{ display: 'flex', flexDirection: 'column', gap: 1.5, minHeight: 0 }}>
                <Box sx={{ display: 'grid', gridTemplateColumns: '1fr 1fr', gap: 1.5 }}>
                  <Button
                    data-deck-autofocus
                    variant={held ? 'contained' : 'outlined'}
                    color={held ? 'warning' : 'inherit'}
                    startIcon={held ? <PlayArrowIcon /> : <PauseIcon />}
                    onClick={holdCurrent}
                    disabled={!held && !scannerState.currentFrequency}
                    sx={{ minHeight: 72, fontSize: '1.15rem' }}
                  >
                    {held ? 'Resume' : 'Hold'}
                  </Button>
                  <Button
                    variant="outlined"
                    color="inherit"
                    startIcon={<SkipNextIcon />}
                    onClick={skipCurrent}
                    disabled={!scannerState.currentFrequency}
                    sx={{ minHeight: 72, fontSize: '1.15rem' }}
                  >
                    Skip
                  </Button>
                </Box>
                <Typography variant="subtitle2" color="text.secondary" sx={{ mt: 0.5 }}>Recent</Typography>
                <Box data-deck-scroll sx={{ flex: 1, minHeight: 0, overflowY: 'auto', pr: 0.5 }}>
                  <DeckCallList calls={scanner.callLog} playingId={audio.playingId} onPlay={audio.playRawAudio} nameFor={scanner.nameFor} limit={4} dense />
                </Box>
              </Box>
            </Box>
          )}

          {tab === 'channels' && (
            <Box sx={{ height: '100%', display: 'flex', flexDirection: 'column' }}>
            <ZonePicker large receiver={app.receiver} busy={app.changingZone} onChange={app.setZone} />
            <Box sx={{ flex: 1, minHeight: 0 }}>
            <DeckChannelGrid
              channels={scanner.channels}
              manualHold={manualHold}
              currentFrequency={scannerState.currentFrequency}
              loaded={scanner.channelsLoaded}
              onManage={dialog.channels.open}
              onHold={app.handleHold}
              onToggleAvoid={app.handleToggleAvoid}
              monitoring={app.monitoring}
              onMonitor={app.toggleMonitor}
            />
            </Box>
            </Box>
          )}

          {tab === 'log' && (
            <Box sx={{ height: '100%', display: 'flex', flexDirection: 'column', gap: 1.5 }}>
              <Box sx={{ display: 'flex', alignItems: 'center', gap: 2 }}>
                <Typography variant="h6" sx={{ flex: 1 }}>Transmissions</Typography>
                <SegmentedControl
                  value={logView}
                  onChange={setLogView}
                  segments={[{ value: 'live', label: 'Live' }, { value: 'full', label: 'Search & history' }]}
                />
              </Box>
              <Box data-deck-scroll sx={{ flex: 1, minHeight: 0, overflowY: logView === 'live' ? 'auto' : 'hidden', display: 'flex', flexDirection: 'column' }}>
                {logView === 'live' ? (
                  <DeckCallList calls={scanner.callLog} playingId={audio.playingId} onPlay={audio.playRawAudio} nameFor={scanner.nameFor} />
                ) : (
                  <TransmissionLog
                    liveLogs={scanner.callLog}
                    playingId={audio.playingId}
                    onPlay={audio.playRawAudio}
                    onDelete={scanner.deleteEntry}
                    highlight={app.highlightLog}
                    loaded={scanner.logLoaded}
                    toneOutIds={app.toneOutIds}
                    nameFor={scanner.nameFor}
                  />
                )}
              </Box>
            </Box>
          )}

          {tab === 'events' && (
            <Box data-deck-scroll sx={{ height: '100%', overflowY: 'auto', display: 'flex', flexDirection: 'column' }}>
              <EventLog
                events={scanner.radioEvents}
                transcriptions={app.eventTranscriptions}
                onClear={scanner.clearEvents}
                onEventClick={e => { app.handleEventClick(e); setLogView('full'); setTab('log'); }}
              />
            </Box>
          )}
        </Box>

        {audio.nowPlaying && (
          <NowPlayingBar
            nowPlaying={audio.nowPlaying}
            isPaused={audio.isPaused}
            getPosition={audio.getPosition}
            playbackRate={audio.playbackRate}
            onTogglePause={audio.togglePause}
            onSeek={audio.seek}
            onSetRate={audio.setRate}
            onStop={audio.stop}
          />
        )}

        <ButtonHints hints={hints} />

        <DeckMenu open={menuOpen} onClose={() => setMenuOpen(false)} items={menuItems} />
        <AppDialogs app={app} />

        {!started && (
          <Box
            role="button"
            tabIndex={0}
            aria-label="Start OpenScanner"
            onClick={() => void audio.initAudio()}
            sx={{
              position: 'fixed', inset: 0, zIndex: 2000, display: 'grid', placeItems: 'center',
              bgcolor: 'rgba(8,9,11,0.88)', backdropFilter: 'blur(4px)', cursor: 'pointer',
            }}
          >
            <Box sx={{ textAlign: 'center' }}>
              <Typography variant="h4" sx={{ fontWeight: 800, mb: 1 }}>OpenScanner</Typography>
              <Typography sx={{ color: 'text.secondary', mb: 3 }}>Live audio starts when you press a button</Typography>
              <Box sx={{ display: 'inline-flex', alignItems: 'center', gap: 1.5, px: 3, py: 1.5, borderRadius: 99, border: '2px solid', borderColor: 'primary.main' }}>
                <SportsEsportsIcon color="primary" />
                <Typography sx={{ fontWeight: 700, fontSize: '1.2rem' }}>Press A or tap to start</Typography>
              </Box>
            </Box>
          </Box>
        )}

        <Snackbar open={!!scanner.errorMsg} autoHideDuration={6000} onClose={app.dismissError} anchorOrigin={{ vertical: 'top', horizontal: 'center' }}>
          <Alert onClose={app.dismissError} severity="error" variant="filled" sx={{ width: '100%' }}>{scanner.errorMsg}</Alert>
        </Snackbar>
      </Box>
    </ThemeProvider>
  );
}
