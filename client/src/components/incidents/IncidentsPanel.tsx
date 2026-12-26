/**
 * The incident board: the last day's AI-analysed incidents as a dense live list, like a
 * dispatcher's CAD screen, with one of them open beside it. It is the /incidents page, and can
 * be on the dashboard too. It shows what was heard on the radio, not official dispatch data.
 */
import { memo, useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState } from 'react';
import { Box, Button, Chip, CircularProgress, FormControlLabel, Switch, Typography } from '@mui/material';
import CrisisAlertIcon from '@mui/icons-material/CrisisAlert';
import IncidentBoard from './IncidentBoard';
import IncidentDetail from './IncidentDetail';
import SegmentedControl from '../common/SegmentedControl';
import EmptyState from '../common/EmptyState';
import { useIncidentBoard } from '../../hooks/useIncidentBoard';
import { useNarrow } from '../../hooks/useNarrow';
import { channelTowns, isOver, passesFilter, townOf, type BoardFilter } from '../../lib/incidentBoard';
import type { Channel, IncidentCall } from '../../types';

/** Rows drawn until more are asked for. */
const ROWS = 200;
/** Narrower than this, an open incident takes the board's place instead of sitting beside it. */
const BESIDE_WIDTH = 760;
const HIDE_CLEARED_KEY = 'incidentsHideCleared';
const HIDE_VAGUE_KEY = 'incidentsHideVague';

const readFlag = (key: string) => {
  try { return localStorage.getItem(key) === 'true'; } catch { return false; }
};
const writeFlag = (key: string, on: boolean) => {
  try { localStorage.setItem(key, String(on)); } catch { /* storage unavailable */ }
};

/** Whether a key press belongs to something else: typing, a dialog, or a control that uses the key itself. */
function keyIsTaken(e: KeyboardEvent): boolean {
  if (e.defaultPrevented || e.ctrlKey || e.metaKey || e.altKey) return true;
  if (document.querySelector('[role=dialog], [role=menu], [role=listbox]')) return true;
  const target = e.target instanceof HTMLElement ? e.target : null;
  if (target?.closest('input:not([type=checkbox]), textarea, select, [contenteditable=true], [role=combobox], [role=slider]')) return true;
  return (e.key === 'Enter' || e.key === ' ') && !!target?.closest('button, a, input, [role=button], [role=tab]');
}

interface Props {
  channels: Channel[];
  /** Calls that set off a fire tone-out alert. */
  toneOutIds: ReadonlySet<string>;
  playingId: string | null;
  /** Plays a call, or stops it if it is the one playing. */
  onPlay: (call: IncidentCall) => void;
  /** One panel of the dashboard: the keys work only while it has the focus. */
  embedded?: boolean;
}

function IncidentsPanel({ channels, toneOutIds, playingId, onPlay, embedded = false }: Props) {
  const { board, dispatch, connected, caps, failed } = useIncidentBoard();
  const { incidents, now, openId } = board;
  const rootRef = useRef<HTMLDivElement>(null);
  const beside = !useNarrow(rootRef, BESIDE_WIDTH);

  const [filter, setFilter] = useState<BoardFilter>(() => ({
    group: 'all', hideCleared: readFlag(HIDE_CLEARED_KEY), hideVague: readFlag(HIDE_VAGUE_KEY),
  }));
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [callId, setCallId] = useState<string | null>(null);
  const boardRef = useRef<HTMLDivElement>(null);
  const [showAll, setShowAll] = useState(false);

  const towns = useMemo(() => channelTowns(channels, incidents), [channels, incidents]);
  // The selected one stays, even when a filter would now hide it, so it isn't lost while being read.
  const visible = useMemo(
    () => incidents.filter(i => i.id === selectedId || passesFilter(i, filter, now, toneOutIds)),
    [incidents, selectedId, filter, now, toneOutIds],
  );
  const rows = useMemo(() => (showAll ? visible : visible.slice(0, ROWS)), [visible, showAll]);
  const active = useMemo(() => incidents.filter(i => !isOver(i, now)).length, [incidents, now]);
  const opened = openId ? incidents.find(i => i.id === openId) : undefined;

  const changeFilter = (change: Partial<BoardFilter>) => {
    setFilter(f => ({ ...f, ...change }));
    if (!openId) setSelectedId(null);
  };

  const open = useCallback((id: string) => {
    setSelectedId(id);
    setCallId(null);
    dispatch({ type: 'open', id });
  }, [dispatch]);
  const close = useCallback(() => {
    setCallId(null);
    dispatch({ type: 'open', id: null });
  }, [dispatch]);

  // Opening or closing an incident that takes the board's place removes what had the focus, and the keys with it.
  const boardShown = beside || !opened;
  const wasShown = useRef(boardShown);
  useLayoutEffect(() => {
    if (wasShown.current === boardShown) return;
    wasShown.current = boardShown;
    if (document.activeElement === document.body) (boardRef.current ?? rootRef.current)?.focus({ preventScroll: true });
  }, [boardShown]);

  /** Acts on a key press, and reports whether it was one of the board's. */
  const handleKey = (key: string): boolean => {
    const step = key === 'ArrowDown' ? 1 : key === 'ArrowUp' ? -1 : 0;
    // Off the control last clicked, which would take the Enter or Space that follows.
    if (step) (boardRef.current ?? rootRef.current)?.focus({ preventScroll: true });
    if (step && opened) {
      const at = opened.calls.findIndex(c => c.id === callId);
      setCallId(opened.calls[at + step]?.id ?? (step > 0 ? callId : null));
      return true;
    }
    const at = rows.findIndex(i => i.id === selectedId);
    if (step) {
      setSelectedId(rows[at + step]?.id ?? (step > 0 ? selectedId : null));
      return true;
    }
    if (key === 'Escape') {
      if (opened) close();
      else if (selectedId) setSelectedId(null);
      else return false;
      return true;
    }
    if (key === 'Enter') {
      if (opened) close();
      else if (rows.length) open(rows[Math.max(0, at)].id);
      return true;
    }
    if (key === ' ') {
      const inc = opened ?? rows[at];
      if (!inc) return false;
      onPlay((opened && inc.calls.find(c => c.id === callId)) || inc.calls[inc.calls.length - 1]);
      return true;
    }
    return false;
  };
  const latestKey = useRef(handleKey);
  useEffect(() => { latestKey.current = handleKey; });
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (embedded && !(e.target instanceof Node && rootRef.current?.contains(e.target))) return;
      if (!keyIsTaken(e) && latestKey.current(e.key)) e.preventDefault();
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [embedded]);

  const aiReady = caps?.supported && caps.enabled;
  const empty = caps && !aiReady && incidents.length === 0 ? (
    <EmptyState
      icon={<CrisisAlertIcon />}
      title={caps.supported ? 'AI call analysis is off' : 'AI call analysis is not available'}
      hint={caps.supported
        ? 'Turn on “AI call analysis” in Settings → Transcription to list incidents.'
        : 'It needs a remote WhisperServer that supports /transmission. Set one up in Settings → Transcription.'}
    />
  ) : !board.loaded && failed ? (
    <EmptyState title="Could not load incidents" hint="The server did not respond. Trying again shortly." />
  ) : !board.loaded ? (
    <Box sx={{ display: 'flex', justifyContent: 'center', p: 6 }}><CircularProgress size={24} aria-label="Loading incidents" /></Box>
  ) : incidents.length === 0 ? (
    <EmptyState title="No incidents in the last 24 hours" />
  ) : visible.length === 0 ? (
    <EmptyState title="Every incident is hidden by the filters" />
  ) : null;

  const detail = opened && (
    <IncidentDetail
      incident={opened} town={townOf(opened, towns)} now={now} callId={callId} playingId={playingId}
      onSelectCall={setCallId} onPlay={onPlay} onClose={close}
    />
  );

  return (
    <Box ref={rootRef} tabIndex={-1} sx={{ flex: 1, minHeight: 0, minWidth: 0, width: '100%', display: 'flex', flexDirection: 'column', color: 'text.primary', outline: 'none' }}>
      {boardShown && (
        <Box component="header" sx={{
          display: 'flex', flexWrap: 'wrap', alignItems: 'center', columnGap: 2, rowGap: 1, px: { xs: 1.5, sm: 2 }, py: 1,
          borderBottom: '1px solid', borderColor: 'surface.border', bgcolor: 'surface.surface',
        }}>
          <Box sx={{ display: 'flex', alignItems: 'center', gap: 1 }}>
            <CrisisAlertIcon sx={{ color: 'primary.main' }} />
            <Typography variant="h6" component={embedded ? 'h2' : 'h1'} sx={{ fontWeight: 700, fontSize: '1.05rem' }}>Incidents</Typography>
            <Chip
              size="small" label={connected ? 'LIVE' : 'OFFLINE'} color={connected ? 'primary' : 'default'}
              variant={connected ? 'filled' : 'outlined'} sx={{ fontSize: 11, height: 20, fontWeight: 700 }}
            />
          </Box>
          <Typography variant="body2" color="text.secondary">
            {active} active · {incidents.length} in 24 h{visible.length !== incidents.length && ` · ${visible.length} shown`}
          </Typography>
          <SegmentedControl<BoardFilter['group']>
            size="small" aria-label="Kind of call" value={filter.group} onChange={group => changeFilter({ group })}
            segments={[
              { value: 'all', label: 'All' }, { value: 'fire', label: 'Fire' },
              { value: 'medical', label: 'Medical' }, { value: 'police', label: 'Police' },
            ]}
          />
          <FormControlLabel
            sx={{ mx: 0 }} slotProps={{ typography: { variant: 'body2' } }} label="Hide cleared"
            control={<Switch size="small" checked={filter.hideCleared} onChange={(_, on) => { writeFlag(HIDE_CLEARED_KEY, on); changeFilter({ hideCleared: on }); }} />}
          />
          <FormControlLabel
            sx={{ mx: 0 }} slotProps={{ typography: { variant: 'body2' } }} label="Hide vague"
            title="Single calls with no type, location or status: often only chatter"
            control={<Switch size="small" checked={filter.hideVague} onChange={(_, on) => { writeFlag(HIDE_VAGUE_KEY, on); changeFilter({ hideVague: on }); }} />}
          />
          <Button size="small" onClick={() => dispatch({ type: 'seen' })} disabled={incidents.length === 0} sx={{ ml: { md: 'auto' } }}>Mark all seen</Button>
        </Box>
      )}

      <Box sx={{ flex: 1, minHeight: 0, display: 'flex' }}>
        {boardShown && (
          <Box sx={{ flex: 1, minWidth: 0, display: 'flex', flexDirection: 'column' }}>
            {empty ?? (
              <IncidentBoard ref={boardRef} incidents={rows} board={board} toneOutIds={toneOutIds} selectedId={selectedId} onOpen={open} />
            )}
            {rows.length < visible.length && (
              <Button size="small" onClick={() => setShowAll(true)} sx={{ borderRadius: 0 }}>
                Show all {visible.length} incidents
              </Button>
            )}
          </Box>
        )}
        {detail && (
          <Box sx={beside
            ? { width: 'clamp(340px, 34%, 480px)', flexShrink: 0, borderLeft: '1px solid', borderColor: 'surface.border', minHeight: 0 }
            : { flex: 1, minWidth: 0, minHeight: 0 }}>
            {detail}
          </Box>
        )}
      </Box>
    </Box>
  );
}

// The dashboard redraws on every scanner update; the board only for its own data.
export default memo(IncidentsPanel);
