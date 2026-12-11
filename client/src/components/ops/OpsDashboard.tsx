/**
 * The Ops dashboard layout: channels on the left; what is on the air now and a dense call log
 * in the middle; tone-outs, today's numbers and radio health on the right. The default layout;
 * Settings → Display switches back to the classic one.
 */
import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { Box, Button, Dialog, DialogActions, DialogContent, DialogTitle, MenuItem, TextField, useMediaQuery } from '@mui/material';
import type { Channel } from '../../types';
import type { ScannerApp } from '../../hooks/useScannerApp';
import { surface } from '../../theme/tokens';
import EventLog from '../history/EventLog';
import TransmissionLog from '../history/TransmissionLog';
import { useChannelActivity, useInsights } from './opsData';
import ZonePicker from '../channels/ZonePicker';
import OpsChannelList from './OpsChannelList';
import NowReceiving from './NowReceiving';
import InsightsRail from './InsightsRail';

const panel = {
  bgcolor: surface.surface, border: `1px solid ${surface.border}`, borderRadius: '10px', overflow: 'hidden',
} as const;

export default function OpsDashboard({ app }: { app: ScannerApp }) {
  const { scanner, scannerState, audio, dialog, manualHold } = app;
  const { stats, activity, sys } = useInsights();
  const [saving, setSaving] = useState<Channel | null>(null);
  const [temporary, setTemporary] = useState<Channel[]>([]);
  const gpsRevision = useRef(0);
  const refreshChannels = scanner.refreshChannels;
  useEffect(() => {
    const update = () => fetch('/api/local-stations/gps-status').then(r => r.json()).then(data => { setTemporary(Array.isArray(data.temporaryChannels) ? data.temporaryChannels : []); if (data.radioZone && data.revision > gpsRevision.current) { gpsRevision.current = data.revision; refreshChannels(); } }).catch(() => {});
    update(); const timer = setInterval(update, 5000); return () => clearInterval(timer);
  }, [refreshChannels]);
  const allChannels = useMemo(() => [...scanner.channels, ...temporary.filter(t => !scanner.channels.some(c => Math.abs(c.frequency - t.frequency) < 0.00005))], [scanner.channels, temporary]);
  const rows = useChannelActivity(allChannels, scannerState, scanner.callLog, manualHold, stats);
  const narrow = useMediaQuery('(max-width: 899.95px)');

  // Act on the channel the band shows: with a wideband bank the scanner's own current
  // frequency is null, so the generic "hold / skip current" would do nothing.
  const { resumeScan, handleHold, holdCurrent } = app;
  const { handleSkip } = scanner;
  const holdShown = useCallback((ch?: Channel) => {
    if (manualHold != null) resumeScan();
    else if (ch) handleHold(ch);
    else holdCurrent();
  }, [manualHold, resumeScan, handleHold, holdCurrent]);
  const skipShown = useCallback((frequency?: number) => handleSkip(frequency), [handleSkip]);

  return (
    <Box sx={{
      height: { lg: '100%' }, display: 'grid', gap: 1.25,
      gridTemplateColumns: { xs: 'minmax(0, 1fr)', md: '280px minmax(0, 1fr)', lg: '270px minmax(0, 1fr) 260px', xl: '300px minmax(0, 1fr) 300px' },
    }}>
      <Dialog open={!!saving} onClose={() => setSaving(null)} fullWidth maxWidth="xs">
        <DialogTitle>Add GPS channel</DialogTitle>
        <DialogContent sx={{ display: 'flex', flexDirection: 'column', gap: 2, pt: '12px !important' }}>
          <TextField label="Name" value={saving?.alphaTag ?? ''} onChange={e => setSaving(c => c ? { ...c, alphaTag: e.target.value } : c)} />
          <TextField label="Frequency (MHz)" value={saving?.frequency ?? ''} disabled />
          <TextField select label="Mode" value={saving?.mode ?? 'NFM'} onChange={e => setSaving(c => c ? { ...c, mode: e.target.value } : c)}><MenuItem value="NFM">NFM</MenuItem><MenuItem value="P25">P25</MenuItem><MenuItem value="DMR">DMR</MenuItem></TextField>
        </DialogContent>
        <DialogActions><Button onClick={() => setSaving(null)}>Cancel</Button><Button disabled={!saving?.alphaTag.trim()} onClick={() => { if (saving) { void scanner.handleSaveChannel({ ...saving, id: undefined }); setSaving(null); } }}>Add channel</Button></DialogActions>
      </Dialog>
      {/* Channels: left rail on desktop, after the log on a phone. */}
      <Box sx={{ display: 'flex', flexDirection: 'column', minHeight: { xs: 360, md: 640, lg: 0 }, maxHeight: { md: 640, lg: 'none' }, order: { xs: 2, md: 0 } }}>
        <ZonePicker receiver={app.receiver} busy={app.changingZone} onChange={app.setZone} />
        <OpsChannelList rows={rows} loaded={scanner.channelsLoaded} nameFor={scanner.nameFor}
          onHold={app.handleHold} onToggleAvoid={app.handleToggleAvoid} onSaveTemporary={setSaving} onEdit={dialog.channels.open}
          monitoring={app.monitoring} onMonitor={app.toggleMonitor} />
      </Box>

      <Box sx={{ display: 'flex', flexDirection: 'column', gap: 1.25, minHeight: 0, minWidth: 0, order: { xs: 1, md: 0 } }}>
        <NowReceiving variant={narrow ? 'card' : 'strip'} state={scannerState} analyser={audio.audioAnalyser} manualHold={manualHold}
          channelCount={scanner.channels.filter(c => !c.avoid).length} nameFor={scanner.nameFor}
          onSkip={skipShown} onHold={holdShown} onFocusChannel={app.handleHold} />
        <Box sx={{ ...panel, flex: 1, display: 'flex', flexDirection: 'column', minHeight: { xs: 520, md: 520, lg: 0 } }}>
          <TransmissionLog
            dense
            liveLogs={scanner.callLog}
            playingId={audio.playingId}
            onPlay={audio.playRawAudio}
            onDelete={scanner.deleteEntry}
            highlight={app.highlightLog}
            loaded={scanner.logLoaded}
            toneOutIds={app.toneOutIds}
            nameFor={scanner.nameFor}
            aiEnabled={app.mapAvailable}
            incidentSummaries={scanner.incidentSummaries}
          />
        </Box>
      </Box>

      {/* Right rail; below the channel list until the screen is wide enough for three columns. */}
      <Box sx={{
        display: { xs: 'flex', md: 'grid', lg: 'flex' }, flexDirection: 'column', gap: 1.25, minHeight: 0, overflowY: { lg: 'auto' }, order: 3,
        gridColumn: { md: '1 / -1', lg: 'auto' }, gridTemplateColumns: { md: 'repeat(auto-fit, minmax(280px, 1fr))' }, alignItems: { md: 'start', lg: 'stretch' },
      }}>
        {scanner.fireTones.length > 0 && (
          <Box sx={{ ...panel, flexShrink: 0 }}>
            <EventLog compact events={scanner.radioEvents} transcriptions={app.eventTranscriptions}
              onClear={scanner.clearEvents} onEventClick={app.handleEventClick} />
          </Box>
        )}
        <InsightsRail stats={stats} activity={activity} sys={sys} devices={scannerState.devices} />
      </Box>
    </Box>
  );
}
