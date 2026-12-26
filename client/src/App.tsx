import { MuteContext } from './components/channels/MuteContext';
import { SoloChip } from './components/channels/Solo';
import { SoloContext } from './components/channels/SoloContext';
import { TenCodeContext } from './components/history/TenCodeContext';
import { lazy, memo, Suspense, useEffect, useMemo } from 'react';
import { Box, Grid, Snackbar, Alert } from '@mui/material';
import AppHeader from './components/app/AppHeader';
import AppRail from './components/app/AppRail';
import { connectedName } from './lib/receivers';
import ScannerDisplay from './components/scanner/ScannerDisplay';
import ChannelGrid from './components/channels/ChannelGrid';
import ZonePicker from './components/channels/ZonePicker';
import EventLog from './components/history/EventLog';
import DashboardMain from './components/app/DashboardMain';
import NowPlayingBar from './components/scanner/NowPlayingBar';
import ConnectionOverlay from './components/app/ConnectionOverlay';
import AppDialogs from './components/app/AppDialogs';
import { useScannerApp } from './hooks/useScannerApp';
import { useDashboardLayout } from './hooks/useDashboardLayout';
import OpsDashboard from './components/ops/OpsDashboard';
import type { AppView } from './hooks/useAppView';
import type { NameFor } from './lib/aliasLabels';
import type { Channel } from './types';
import type { CallScope } from './lib/callScope';

const RadioDataPage = lazy(() => import('./pages/RadioDataPage'));
const MapPage = lazy(() => import('./pages/MapPage'));
const IncidentsPage = lazy(() => import('./pages/IncidentsPage'));
const ReportPage = lazy(() => import('./pages/ReportPage'));
const StatsPage = lazy(() => import('./pages/StatsPage'));

// Scanner telemetry updates often; the selected page only needs to render for its own data.
const AuxiliaryPane = memo(function AuxiliaryPane({ view, nameFor, onOpenCalls, channels, toneOutIds }: {
  view: Exclude<AppView, 'live'>; nameFor: NameFor; onOpenCalls: (scope: CallScope) => void;
  channels: Channel[]; toneOutIds: ReadonlySet<string>;
}) {
  return (
    <Suspense fallback={null}>
      {view === 'p25-data' || view === 'dmr-data'
        ? <RadioDataPage key={view} protocol={view === 'p25-data' ? 'P25' : 'DMR'} nameFor={nameFor} />
        : view === 'map' ? <MapPage embedded nameFor={nameFor} />
        : view === 'incidents' ? <IncidentsPage channels={channels} toneOutIds={toneOutIds} />
        : view === 'report' ? <ReportPage embedded />
        : <StatsPage nameFor={nameFor} onOpenCalls={onOpenCalls} />}
    </Suspense>
  );
});

const classicPanel = { bgcolor: 'background.paper', borderRadius: 2, overflow: 'hidden', boxShadow: 1 } as const;

function App() {
  const app = useScannerApp();
  const [layout] = useDashboardLayout();
  const {
    volume, setVolume, isFullscreen, toggleFullscreen, dialog, audio, scanner,
    scannerState, manualHold, mapAvailable, view, openLiveOps, openMap, openIncidents, openReport, openStats, updateAvailable, resumeScan,
    handleHold, handleToggleAvoid, handleEventClick, dismissError, showAudioPrompt,
    toneOutIds, eventTranscriptions,
  } = app;
  const stopAudio = app.queue.stop;

  // Not `scanner` itself: that is a new object on every scanner update, and would redraw every mute button.
  const { channels, scanMutes, mutedGroups, changeMute } = scanner;
  const mutes = useMemo(() => ({ channels, scanMutes, mutedGroups, changeMute }), [channels, scanMutes, mutedGroups, changeMute]);

  useEffect(() => {
    stopAudio();
    if (view === 'live') document.title = 'OpenScanner';
  }, [view, stopAudio]);

  return (
    <MuteContext.Provider value={mutes}>
    <SoloContext.Provider value={app.soloing}>
    <TenCodeContext.Provider value={app.tenCodes.meaningFor}>
      <Box sx={{
        display: 'flex', flexDirection: 'column', height: '100vh', width: '100vw',
        bgcolor: 'background.default', overflow: 'hidden', position: 'relative',
        '@media print': { height: 'auto', overflow: 'visible' },
      }}>
        <ConnectionOverlay isConnected={scanner.isConnected} hasConnected={scanner.hasConnected} reconnectAt={scanner.reconnectAt} />

        <Box className="no-print" sx={{ '@media print': { display: 'none' } }}>
        <AppHeader
          isHardwareConnected={scannerState.isHardwareConnected}
          receiverName={connectedName(app.receiver, scannerState)}
          deviceName={scannerState.deviceName}
          devicePort={scannerState.devicePort}
          gps={scannerState.gps}
          volume={volume}
          onVolumeChange={setVolume}
          onToggleMute={app.toggleMute}
          manualHold={manualHold}
          onResume={resumeScan}
          isFullscreen={isFullscreen}
          onToggleFullscreen={toggleFullscreen}
          onOpenFireTones={dialog.fireTones.open}
          onOpenSettings={dialog.settings.open}
          onOpenStats={openStats}
          onOpenAliases={dialog.aliases.open}
          updateAvailable={updateAvailable}
          onOpenUpdate={app.openUpdate}
          onOpenPalette={dialog.palette.open}
          onOpenMap={mapAvailable ? openMap : undefined}
          onOpenIncidents={mapAvailable ? openIncidents : undefined}
          onOpenReport={mapAvailable ? openReport : undefined}
          view={view}
          onOpenLiveOps={openLiveOps}
        />
        {app.soloing.solo && (
          <Box sx={{ display: { xs: 'flex', md: 'none' }, justifyContent: 'center', pt: 1, px: 1 }}><SoloChip /></Box>
        )}
        </Box>

        <Box sx={{ display: 'flex', flexGrow: 1, minHeight: 0, minWidth: 0, '@media print': { display: 'block', overflow: 'visible' } }}>
          <Box className="no-print" sx={{ display: { xs: 'none', sm: 'flex' }, '@media print': { display: 'none' } }}>
          <AppRail
            view={view}
            onOpenLiveOps={openLiveOps}
            isFullscreen={isFullscreen}
            onToggleFullscreen={toggleFullscreen}
            onOpenFireTones={dialog.fireTones.open}
            onOpenSettings={dialog.settings.open}
            onOpenStats={openStats}
            onOpenAliases={dialog.aliases.open}
            onOpenMap={mapAvailable ? openMap : undefined}
            onOpenIncidents={mapAvailable ? openIncidents : undefined}
            onOpenReport={mapAvailable ? openReport : undefined}
            updateAvailable={updateAvailable}
          />
          </Box>

          <Box component="main" sx={{ display: 'flex', flexDirection: 'column', flexGrow: 1, minHeight: 0, minWidth: 0, '@media print': { display: 'block', overflow: 'visible' } }}>
            {view !== 'live' ? (
              <AuxiliaryPane view={view} nameFor={scanner.nameFor} onOpenCalls={app.openCalls} channels={channels} toneOutIds={toneOutIds} />
            ) : layout === 'ops' ? (
            <Box sx={{
              flexGrow: 1, minHeight: 0, p: { xs: 1, sm: 1.25 }, overflowY: { xs: 'auto', lg: 'hidden' },
            }}>
              <OpsDashboard app={app} />
            </Box>
            ) : (
            <Box sx={{ flexGrow: 1, p: { xs: 1, sm: 2 }, height: '100%', overflowY: { xs: 'auto', md: 'hidden' } }}>
              <Grid container spacing={2} sx={{ height: { xs: 'auto', md: '100%' } }}>
                {/* Left: scanner hero + channel grid */}
                <Grid size={{ xs: 12, md: 4, lg: 3 }} sx={{ display: 'flex', flexDirection: 'column', height: { xs: 'auto', md: '100%' }, overflow: { xs: 'visible', md: 'hidden' } }}>
                  <Box sx={{ mb: 2 }}>
                    <ScannerDisplay
                      state={scannerState}
                      analyser={audio.audioAnalyser}
                      channels={scanner.channels}
                      onScan={scanner.handleSkip}
                      nameFor={scanner.nameFor}
                    />
                  </Box>
                  <ZonePicker receiver={app.receiver} busy={app.changingZone} onChange={app.setZone} />
                  <ChannelGrid
                    channels={scanner.channels}
                    manualHold={manualHold}
                    loaded={scanner.channelsLoaded}
                    onEdit={dialog.channels.open}
                    onToggleAvoid={handleToggleAvoid}
                    onHold={handleHold}
                    monitoring={app.monitoring}
                    onMonitor={app.toggleMonitor}
                  />
                </Grid>

                {/* Right: events + transmission log */}
                <Grid size={{ xs: 12, md: 8, lg: 9 }} sx={{ height: { xs: { calls: 500, split: 976, incidents: 640 }[app.mainPanel], md: '100%' }, overflow: 'hidden' }}>
                  {/* The calls share one panel with the tone-outs; with incidents, each has its own. */}
                  <Box sx={{ height: '100%', display: 'flex', flexDirection: 'column', ...(app.mainPanel === 'calls' ? classicPanel : { gap: 2 }) }}>
                    {scanner.fireTones.length > 0 && (
                      <Box sx={{ flexShrink: 0, ...(app.mainPanel !== 'calls' && classicPanel) }}>
                        <EventLog
                          events={scanner.radioEvents}
                          transcriptions={eventTranscriptions}
                          onClear={scanner.clearEvents}
                          onEventClick={handleEventClick}
                        />
                      </Box>
                    )}
                    <DashboardMain app={app} fillFrom="md" panelSx={app.mainPanel === 'calls' ? undefined : classicPanel} gap={2} />
                  </Box>
                </Grid>
              </Grid>
            </Box>
            )}
          </Box>
        </Box>

        {view === 'live' && audio.nowPlaying && (
          <NowPlayingBar
            nowPlaying={audio.nowPlaying}
            isPaused={audio.isPaused}
            getPosition={audio.getPosition}
            playbackRate={audio.playbackRate}
            onTogglePause={audio.togglePause}
            onSeek={audio.seek}
            onSetRate={audio.setRate}
            onStop={app.queue.stop}
            onNext={app.queue.playNext}
            onPrevious={app.queue.playPrevious}
            playingAll={app.queue.playingAll}
            remaining={app.queue.remaining}
          />
        )}

        <AppDialogs app={app} />

        <Snackbar open={showAudioPrompt} anchorOrigin={{ vertical: 'top', horizontal: 'center' }}>
          <Alert severity="info" variant="filled" sx={{ width: '100%', cursor: 'pointer' }} onClick={audio.initAudio}>
            Click anywhere to enable live audio
          </Alert>
        </Snackbar>
        <Snackbar
          open={!!scanner.errorMsg}
          autoHideDuration={6000}
          onClose={dismissError}
          anchorOrigin={{ vertical: 'bottom', horizontal: 'center' }}
        >
          <Alert onClose={dismissError} severity="error" variant="filled" sx={{ width: '100%' }}>
            {scanner.errorMsg}
          </Alert>
        </Snackbar>
      </Box>
    </TenCodeContext.Provider>
    </SoloContext.Provider>
    </MuteContext.Provider>
  );
}

export default App;
