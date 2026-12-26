/**
 * The dashboard's main panel, in either layout: the call log, the incident board, or both
 * (Settings → Display → Main panel). Something that opens a call, such as a tone-out or a
 * link, brings up the call log for a while when only incidents are shown.
 */
import { lazy, Suspense, useCallback, useEffect } from 'react';
import { Box, Button, Typography } from '@mui/material';
import ArrowBackIcon from '@mui/icons-material/ArrowBack';
import type { SystemStyleObject } from '@mui/system';
import type { ScannerApp } from '../../hooks/useScannerApp';
import { incidentCallLabel } from '../../lib/incidentBoard';
import type { IncidentCall } from '../../types';
import TransmissionLog from '../history/TransmissionLog';

const IncidentsPanel = lazy(() => import('../incidents/IncidentsPanel'));

/** Room for the two side by side; with less, incidents go above the calls. */
const SIDE_BY_SIDE = '@container (min-width: 1300px)';

interface Props {
  app: ScannerApp;
  dense?: boolean;
  /** From this breakpoint the panel has a fixed height to fill. Below it the page scrolls. */
  fillFrom: 'md' | 'lg';
  /** The look of a panel. The calls and the incidents each get one of their own. */
  panelSx?: SystemStyleObject;
  /** Space between the two. */
  gap?: number;
}

export default function DashboardMain({ app, dense, fillFrom, panelSx, gap }: Props) {
  const { scanner, audio, queue, mainPanel, callsOpened } = app;
  const showIncidents = mainPanel === 'split' || (mainPanel === 'incidents' && !callsOpened);
  const showCalls = mainPanel !== 'incidents' || callsOpened;

  const { playOne, setCalls } = queue;
  const play = useCallback((call: IncidentCall) => {
    if (call.audio_path) playOne(call.id, call.audio_path, call.duration ?? undefined, incidentCallLabel(call));
  }, [playOne]);
  // The log tells the player what "next" and "previous" move along; without it, that is the recent calls.
  const { callLog } = scanner;
  useEffect(() => { if (!showCalls) setCalls(callLog); }, [showCalls, setCalls, callLog]);

  return (
    <Box sx={{ flex: 1, minHeight: 0, minWidth: 0, display: 'flex', flexDirection: 'column', containerType: 'inline-size' }}>
      <Box sx={{ flex: 1, minHeight: 0, display: 'flex', flexDirection: 'column', gap, ...(showCalls && showIncidents && { [SIDE_BY_SIDE]: { flexDirection: 'row' } }) }}>
        {showIncidents && (
          <Box key="incidents" data-testid="dashboard-incidents" sx={{
            ...panelSx, display: 'flex', flexDirection: 'column', minHeight: 0, minWidth: 0,
            flex: { xs: 'none', [fillFrom]: '1 1 0' }, height: { xs: showCalls ? 460 : 640, [fillFrom]: 'auto' },
          }}>
            <Suspense fallback={null}>
              <IncidentsPanel embedded channels={scanner.channels} toneOutIds={app.toneOutIds} playingId={audio.playingId} onPlay={play} />
            </Suspense>
          </Box>
        )}
        {showCalls && (
          <Box key="calls" sx={{ ...panelSx, flex: '1 1 0', minHeight: { xs: showIncidents ? 460 : 0, [fillFrom]: 0 }, minWidth: 0, display: 'flex', flexDirection: 'column' }}>
            {mainPanel === 'incidents' && (
              <Box sx={{ display: 'flex', alignItems: 'center', gap: 1, px: 1, py: 0.5, borderBottom: '1px solid', borderColor: 'surface.border', bgcolor: 'surface.raised' }}>
                <Button size="small" startIcon={<ArrowBackIcon />} onClick={app.closeCalls}>Back to incidents</Button>
                <Typography variant="body2" color="text.secondary" noWrap>Call log</Typography>
              </Box>
            )}
            <TransmissionLog
              dense={dense}
              liveLogs={callLog}
              playingId={audio.playingId}
              onPlay={playOne}
              onPlayFrom={queue.playFrom}
              onCallsShown={setCalls}
              onDelete={scanner.deleteEntry}
              highlight={app.highlightLog}
              loaded={scanner.logLoaded}
              toneOutIds={app.toneOutIds}
              nameFor={scanner.nameFor}
              aiEnabled={app.mapAvailable}
              incidentSummaries={scanner.incidentSummaries}
              scope={app.callScope}
              onClearScope={app.clearCallScope}
            />
          </Box>
        )}
      </Box>
    </Box>
  );
}
