/**
 * The daily report (/report or the app's right pane): every AI-analysed incident of one day,
 * with its summary, the units involved and its follow-ups, plus the day's totals. Pick the
 * day with ?date=YYYY-MM-DD or the arrows. The original transmissions stay folded under each
 * incident until asked for.
 */
import { useCallback, useEffect, useMemo, useState } from 'react';
import { Box, Button, ButtonBase, Checkbox, Chip, CircularProgress, GlobalStyles, ListItemText, MenuItem, Select, IconButton, InputAdornment, TextField, Tooltip, Typography } from '@mui/material';
import { alpha, ThemeProvider } from '@mui/material/styles';
import { flushSync } from 'react-dom';
import ChevronLeft from '@mui/icons-material/ChevronLeft';
import ChevronRight from '@mui/icons-material/ChevronRight';
import PrintIcon from '@mui/icons-material/Print';
import SearchIcon from '@mui/icons-material/Search';
import PlayArrow from '@mui/icons-material/PlayArrow';
import Stop from '@mui/icons-material/Stop';
import ExpandMore from '@mui/icons-material/ExpandMore';
import ExpandLess from '@mui/icons-material/ExpandLess';
import SummarizeIcon from '@mui/icons-material/Summarize';
import EventBusyIcon from '@mui/icons-material/EventBusy';
import NowPlayingBar from '../components/scanner/NowPlayingBar';
import EmptyState from '../components/common/EmptyState';
import TenCodeText from '../components/history/TenCodeText';
import { incidentUnits } from '../components/history/logGrouping';
import SegmentedControl from '../components/common/SegmentedControl';
import { apiJson } from '../components/common/apiBase';
import { useAudioPipeline } from '../hooks/useAudioPipeline';
import { CALL_GROUPS, GROUP_ORDER, callTypeLabel, groupIncidents, groupOf, type CallGroup, type MapIncident } from '../lib/callTypes';
import type { AiCapabilities, MapCall } from '../types';
import { typography } from '../theme/tokens';
import { createPrintTheme } from '../theme/theme';

const MONO = typography.mono;
const QUERY_LIMIT = 5000;
type Order = 'newest' | 'oldest';

/* ------------------------------------------------------------------ dates */

const pad = (n: number) => String(n).padStart(2, '0');
const dayKey = (d: Date) => `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
const startOfDay = (d: Date) => new Date(d.getFullYear(), d.getMonth(), d.getDate());
const addDays = (d: Date, n: number) => new Date(d.getFullYear(), d.getMonth(), d.getDate() + n);

/** The stations (channels) named by ?station=…, repeatable; none means every station. */
const stationsFromUrl = () => new URLSearchParams(window.location.search).getAll('station').filter(Boolean);

/** The day named by ?date=YYYY-MM-DD, else today (local time). */
function dayFromUrl(): Date {
  const m = /^(\d{4})-(\d{2})-(\d{2})$/.exec(new URLSearchParams(window.location.search).get('date') ?? '');
  return m ? new Date(Number(m[1]), Number(m[2]) - 1, Number(m[3])) : startOfDay(new Date());
}

const timeOf = (iso: string) => Date.parse(iso);
const clock = (iso: string) => new Date(iso).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
const pretty = (s?: string | null) => (s ? s.replace(/_/g, ' ') : '');
/**
 * A follow-up's time as a short clock time. The step's own call is the source when it is known;
 * else the AI's time, which may be a full ISO date ("2026-12-04T04:20:29.99Z") or already short ("09:31").
 */
function stepTime(time: string | null | undefined, call?: MapCall): string {
  if (call) return clock(call.timestamp);
  if (!time) return '';
  return /^\d{4}-\d{2}-\d{2}T/.test(time) && !Number.isNaN(Date.parse(time)) ? clock(time) : time;
}

/** Statuses that mean the incident is over. */
const isClosed = (status: string) => /clear|closed|resolved|complete|transport|cancel|false alarm|unfounded/i.test(status);

/* ---------------------------------------------------------------- helpers */

interface ReportIncident {
  inc: MapIncident;
  group: CallGroup;
  headline: string;
  status: string;
  address: string;
  channels: string[];
  units: string[];
  /** Calls oldest first. */
  calls: MapCall[];
  start: number;
  end: number;
  search: string;
}

function describe(inc: MapIncident): ReportIncident {
  const s = inc.incidentSummary;
  const calls = [...inc.calls].reverse();
  const callType = s?.callType ?? inc.callType;
  const headline = s?.headline || calls.find(c => c.summary)?.summary || callTypeLabel(callType);
  const address = inc.matchedAddress || inc.address || inc.placeName || calls.find(c => c.matchedAddress || c.address)?.address || '';
  const channels = [...new Set(calls.map(c => c.alphaTag).filter(Boolean))];
  const units = s?.units ?? [];
  return {
    inc, group: groupOf(callType), headline, address, channels, units, calls,
    status: pretty(s?.status || inc.incidentStatus),
    start: timeOf(calls[0].timestamp), end: timeOf(calls[calls.length - 1].timestamp),
    search: [headline, s?.summary, address, callTypeLabel(callType), ...channels, ...units,
      ...calls.flatMap(c => [c.summary, c.transcription]), ...(s?.timeline ?? []).map(t => `${t.unit ?? ''} ${t.event}`)]
      .filter(Boolean).join(' ').toLowerCase(),
  };
}

/* ------------------------------------------------------------------ parts */

const Tile = ({ label, value, color, sub }: { label: string; value: string | number; color?: string; sub?: string }) => (
  <Box sx={{ bgcolor: 'surface.surface', border: '1px solid', borderColor: 'surface.border', borderRadius: '10px', px: 1.75, py: 1.25, minWidth: 0,
    borderTop: color ? `3px solid ${color}` : undefined }}>
    <Typography sx={{ fontSize: '0.6875rem', fontWeight: 700, letterSpacing: '0.12em', textTransform: 'uppercase', color: 'text.secondary' }} noWrap>{label}</Typography>
    <Typography sx={{ fontFamily: MONO, fontSize: '1.7rem', fontWeight: 700, lineHeight: 1.15, color: 'text.primary' }}>{value}</Typography>
    {sub && <Typography sx={{ fontSize: '0.7rem', color: 'text.secondary' }} noWrap>{sub}</Typography>}
  </Box>
);

/** Incidents per hour of the day, stacked by call group. */
function HourChart({ incidents, day }: { incidents: ReportIncident[]; day: Date }) {
  const hours = Array.from({ length: 24 }, () => ({ fire: 0, medical: 0, police: 0, other: 0 } as Record<CallGroup, number>));
  const base = day.getTime();
  for (const r of incidents) {
    const h = Math.floor((r.start - base) / 3_600_000);
    if (h >= 0 && h < 24) hours[h][r.group]++;
  }
  const max = Math.max(1, ...hours.map(h => GROUP_ORDER.reduce((n, g) => n + h[g], 0)));
  return (
    <Box sx={{ bgcolor: 'surface.surface', border: '1px solid', borderColor: 'surface.border', borderRadius: '10px', p: 1.75, minWidth: 0 }}>
      <Box sx={{ display: 'flex', alignItems: 'baseline', justifyContent: 'space-between', mb: 1, gap: 2, flexWrap: 'wrap' }}>
        <Typography sx={{ fontSize: '0.6875rem', fontWeight: 700, letterSpacing: '0.12em', textTransform: 'uppercase', color: 'text.secondary' }}>Incidents by hour</Typography>
        <Box sx={{ display: 'flex', gap: 1.5, flexWrap: 'wrap' }}>
          {GROUP_ORDER.map(g => (
            <Box key={g} sx={{ display: 'flex', alignItems: 'center', gap: 0.5, fontSize: '0.6875rem', color: 'text.secondary' }}>
              <Box sx={{ width: 8, height: 8, borderRadius: '2px', bgcolor: CALL_GROUPS[g].color }} />{CALL_GROUPS[g].label}
            </Box>
          ))}
        </Box>
      </Box>
      <Box role="img" aria-label="Incidents by hour of the day" sx={{ display: 'grid', gridTemplateColumns: 'repeat(24, 1fr)', gap: '3px', alignItems: 'end', height: 84 }}>
        {hours.map((h, i) => {
          const total = GROUP_ORDER.reduce((n, g) => n + h[g], 0);
          return (
            <Tooltip key={i} title={`${pad(i)}:00 · ${total} incident${total === 1 ? '' : 's'}`}>
              <Box sx={{ height: '100%', display: 'flex', flexDirection: 'column-reverse', bgcolor: 'surface.raised', borderRadius: '3px', overflow: 'hidden' }}>
                {GROUP_ORDER.map(g => h[g] > 0 && <Box key={g} style={{ height: `${(h[g] / max) * 100}%` }} sx={{ bgcolor: CALL_GROUPS[g].color }} />)}
              </Box>
            </Tooltip>
          );
        })}
      </Box>
      <Box sx={{ display: 'grid', gridTemplateColumns: 'repeat(4, 1fr)', mt: 0.5, fontFamily: MONO, fontSize: '0.6875rem', color: 'text.disabled' }}>
        {['00', '06', '12', '18'].map(h => <span key={h}>{h}:00</span>)}
      </Box>
    </Box>
  );
}

interface CardProps {
  r: ReportIncident;
  playingId: string | null;
  onPlay: (c: MapCall) => void;
}

function IncidentCard({ r, playingId, onPlay }: CardProps) {
  const s = r.inc.incidentSummary;
  const color = CALL_GROUPS[r.group].color;
  const byId = new Map(r.calls.map(c => [c.id, c]));
  const closed = isClosed(r.status);
  // With no AI text to read, the original message is the content, so it starts open.
  const hasAiText = !!(s?.summary || r.calls.some(c => c.summary));
  const [open, setOpen] = useState(!hasAiText);

  const play = (c?: MapCall) => c?.audio_path && (
    <IconButton size="small" onClick={() => onPlay(c)} aria-label={`${playingId === c.id ? 'Stop' : 'Play'} the ${clock(c.timestamp)} call`}
      sx={{ p: 0.25, color: playingId === c.id ? 'error.main' : 'primary.main' }} className="no-print">
      {playingId === c.id ? <Stop sx={{ fontSize: 18 }} /> : <PlayArrow sx={{ fontSize: 18 }} />}
    </IconButton>
  );

  // Follow-ups: the AI timeline when there is one, else each call's own summary.
  const followUps = s?.timeline.length
    ? s.timeline.map((t, i) => ({ key: `${t.callId}-${i}`, time: stepTime(t.time, byId.get(t.callId)), unit: t.unit, text: t.event, call: byId.get(t.callId) }))
    : r.calls.length > 1
      ? r.calls.map(c => ({ key: c.id, time: clock(c.timestamp), unit: null, text: c.summary || c.transcription || '—', call: c }))
      : [];

  return (
    <Box component="article" data-testid="report-incident" sx={{
      position: 'relative', bgcolor: 'surface.surface', border: '1px solid', borderColor: 'surface.border', borderRadius: '12px',
      pl: 2.5, pr: 2, py: 1.75, breakInside: 'avoid',
    }}>
      <Box sx={{ position: 'absolute', left: 0, top: 0, bottom: 0, width: 5, borderRadius: '12px 0 0 12px', bgcolor: color }} />
      <Box sx={{ display: 'grid', gridTemplateColumns: { xs: '1fr', md: '92px minmax(0, 1fr)' }, columnGap: 2, rowGap: 0.5 }}>
        <Box>
          <Typography sx={{ fontFamily: MONO, fontWeight: 700, fontSize: '1.05rem', color: 'text.primary', lineHeight: 1.2 }}>{clock(r.calls[0].timestamp)}</Typography>
          {r.end - r.start >= 60_000 && (
            <Typography sx={{ fontFamily: MONO, fontSize: '0.72rem', color: 'text.secondary' }}>to {clock(r.calls[r.calls.length - 1].timestamp)}</Typography>
          )}
        </Box>
        <Box sx={{ minWidth: 0 }}>
          <Box sx={{ display: 'flex', alignItems: 'center', gap: 0.75, flexWrap: 'wrap', mb: 0.25 }}>
            <Box component="span" sx={{ fontSize: '0.6875rem', fontWeight: 700, px: 0.75, py: 0.1, borderRadius: '5px', color, border: `1px solid ${alpha(color, 0.6)}`, bgcolor: alpha(color, 0.1) }}>
              {callTypeLabel(s?.callType ?? r.inc.callType)}
            </Box>
            {r.status && (
              <Box component="span" sx={{ fontSize: '0.6875rem', fontWeight: 700, px: 0.75, py: 0.1, borderRadius: '5px', textTransform: 'capitalize',
                color: closed ? 'text.secondary' : 'warning.main', border: '1px solid', borderColor: closed ? 'surface.borderStrong' : 'warning.main' }}>
                {r.status}
              </Box>
            )}
            <Typography sx={{ fontSize: '0.72rem', color: 'text.secondary' }}>
              {r.channels.join(', ')} · {r.calls.length} call{r.calls.length === 1 ? '' : 's'}
            </Typography>
          </Box>
          <Typography component="h3" sx={{ fontSize: '1.05rem', fontWeight: 700, color: 'text.primary', lineHeight: 1.3 }}><TenCodeText text={r.headline} alphaTag={r.calls[0].alphaTag} frequency={r.calls[0].frequency} /></Typography>
          {r.address && <Typography sx={{ fontSize: '0.8rem', color: 'text.secondary', mt: 0.1 }}>{r.address}</Typography>}
          {s?.summary && <Typography sx={{ fontSize: '0.88rem', color: 'text.primary', mt: 0.75, lineHeight: 1.5 }}><TenCodeText text={s.summary} alphaTag={r.calls[0].alphaTag} frequency={r.calls[0].frequency} /></Typography>}
          {r.units.length > 0 && (
            <Box sx={{ display: 'flex', gap: 0.5, flexWrap: 'wrap', mt: 0.9 }}>
              {incidentUnits(s).map(u => (
                <Box key={u} component="span" sx={{ fontFamily: MONO, fontSize: '0.7rem', fontWeight: 600, px: 0.75, py: 0.15, borderRadius: '5px', bgcolor: 'surface.raised', color: 'text.primary' }}>{u}</Box>
              ))}
            </Box>
          )}

          {followUps.length > 0 && (
            <Box sx={{ mt: 1.25 }}>
              <Typography sx={{ fontSize: '0.6875rem', fontWeight: 700, letterSpacing: '0.12em', textTransform: 'uppercase', color: 'text.disabled', mb: 0.5 }}>Follow-ups</Typography>
              <Box component="ol" sx={{ listStyle: 'none', m: 0, p: 0, borderLeft: '2px solid', borderColor: 'surface.border', ml: 0.5 }}>
                {followUps.map(f => (
                  <Box component="li" key={f.key} sx={{ position: 'relative', display: 'flex', alignItems: 'baseline', gap: 1, pl: 1.5, py: 0.3 }}>
                    <Box sx={{ position: 'absolute', left: -5, top: 10, width: 8, height: 8, borderRadius: '50%', bgcolor: color }} />
                    <Typography sx={{ fontFamily: MONO, fontSize: '0.72rem', color: 'text.secondary', flexShrink: 0, minWidth: 64 }}>{f.time}</Typography>
                    <Typography sx={{ fontSize: '0.82rem', color: 'text.primary', minWidth: 0, flex: 1 }}>
                      {f.unit && <Box component="b" sx={{ fontFamily: MONO, fontSize: '0.76rem', mr: 0.75 }}>{f.unit}</Box>}
                      {f.call ? <TenCodeText text={f.text} alphaTag={f.call.alphaTag} frequency={f.call.frequency} /> : f.text}
                    </Typography>
                    {play(f.call)}
                  </Box>
                ))}
              </Box>
            </Box>
          )}

          {(s?.omitted ?? 0) > 0 && (
            <Typography sx={{ fontSize: '0.7rem', color: 'text.disabled', mt: 0.5 }}>
              {s!.omitted} statement{s!.omitted === 1 ? '' : 's'} left out because the recordings don't support {s!.omitted === 1 ? 'it' : 'them'}.
            </Typography>
          )}

          {hasAiText && <ButtonBase onClick={() => setOpen(o => !o)} aria-expanded={open} className="no-print"
            sx={{ mt: 1, fontSize: '0.74rem', fontWeight: 600, color: 'text.secondary', borderRadius: '6px', px: 0.75, py: 0.25, ml: -0.75, '&:hover': { color: 'text.primary', bgcolor: 'surface.raised' } }}>
            {open ? <ExpandLess sx={{ fontSize: 18, mr: 0.25 }} /> : <ExpandMore sx={{ fontSize: 18, mr: 0.25 }} />}
            {open ? 'Hide' : 'Show'} original message{r.calls.length === 1 ? '' : 's'}
          </ButtonBase>}
          {open && (
            <Box sx={{ mt: hasAiText ? 0.5 : 0.75, display: 'flex', flexDirection: 'column', gap: 0.5 }}>
              {r.calls.map(c => (
                <Box key={c.id} sx={{ display: 'flex', alignItems: 'baseline', gap: 1, bgcolor: 'surface.raised', borderRadius: '8px', px: 1.25, py: 0.75 }}>
                  <Typography sx={{ fontFamily: MONO, fontSize: '0.72rem', color: 'text.secondary', flexShrink: 0 }}>{clock(c.timestamp)}</Typography>
                  <Typography sx={{ fontSize: '0.72rem', fontWeight: 700, color: 'text.secondary', flexShrink: 0 }}>{c.alphaTag}</Typography>
                  <Typography sx={{ fontSize: '0.82rem', fontStyle: 'italic', color: c.transcription ? 'text.primary' : 'text.disabled', flex: 1, minWidth: 0, overflowWrap: 'anywhere' }}>
                    {c.transcription ? <TenCodeText text={c.transcription} alphaTag={c.alphaTag} frequency={c.frequency} /> : 'No transcript'}
                  </Typography>
                  {play(c)}
                </Box>
              ))}
            </Box>
          )}
        </Box>
      </Box>
    </Box>
  );
}

/* ------------------------------------------------------------------- page */

/**
 * True while the browser prints (the Print button or Ctrl+P). The state is flushed inside
 * beforeprint so the light theme is on the page before the browser lays it out for paper.
 */
function usePrinting() {
  const [printing, setPrinting] = useState(false);
  useEffect(() => {
    const on = () => flushSync(() => setPrinting(true));
    const off = () => setPrinting(false);
    window.addEventListener('beforeprint', on);
    window.addEventListener('afterprint', off);
    return () => {
      window.removeEventListener('beforeprint', on);
      window.removeEventListener('afterprint', off);
    };
  }, []);
  return printing;
}

const printTheme = createPrintTheme();

/** The report, drawn in the light print theme while printing so a printout is dark text on white. */
export default function ReportPage({ embedded = false }: { embedded?: boolean }) {
  const printing = usePrinting();
  const content = <ReportContent embedded={embedded} />;
  return printing ? <ThemeProvider theme={printTheme}>{content}</ThemeProvider> : content;
}

function ReportContent({ embedded }: { embedded: boolean }) {
  const [day, setDay] = useState(dayFromUrl);
  // The calls loaded, tagged with their day so switching days shows the spinner, not the old day.
  const [loaded, setLoaded] = useState<{ key: string; calls: MapCall[] } | null>(null);
  const [caps, setCaps] = useState<AiCapabilities | null>(null);
  const [query, setQuery] = useState('');
  const [groups, setGroups] = useState<Set<CallGroup>>(() => new Set());
  const [order, setOrder] = useState<Order>('newest');
  // A station report: only incidents heard on these channels, totals included.
  const [stations, setStations] = useState<string[]>(stationsFromUrl);

  const volume = useMemo(() => {
    try {
      const v = parseFloat(localStorage.getItem('scannerVolume') ?? '');
      return Number.isFinite(v) ? v : 1;
    } catch {
      return 1;
    }
  }, []);
  const audio = useAudioPipeline(volume, { live: !embedded });
  const stopAudio = audio.stop;

  useEffect(() => () => stopAudio(), [stopAudio]);

  const isToday = dayKey(day) === dayKey(new Date());
  const calls = loaded?.key === dayKey(day) ? loaded.calls : null;
  useEffect(() => {
    document.title = `${stations.length ? `${stations.join(', ')} · ` : ''}Daily Report · ${day.toLocaleDateString([], { month: 'short', day: 'numeric' })} · OpenScanner`;
    const url = new URL(window.location.href);
    if (isToday) url.searchParams.delete('date'); else url.searchParams.set('date', dayKey(day));
    url.searchParams.delete('station');
    for (const st of stations) url.searchParams.append('station', st);
    window.history.replaceState(null, '', url);
  }, [day, isToday, stations]);

  useEffect(() => { void apiJson<AiCapabilities>('/api/ai/capabilities').then(c => setCaps(c ?? { supported: false, enabled: false })); }, []);

  useEffect(() => {
    let cancelled = false;
    const load = () => apiJson<MapCall[]>(
      `/api/ai/incidents?since=${encodeURIComponent(day.toISOString())}&until=${encodeURIComponent(addDays(day, 1).toISOString())}&limit=${QUERY_LIMIT}`,
    ).then(result => { if (!cancelled) setLoaded({ key: dayKey(day), calls: result ?? [] }); });
    void load();
    // Today's report keeps up as calls are analysed.
    const t = isToday ? setInterval(load, 60_000) : undefined;
    return () => { cancelled = true; clearInterval(t); };
  }, [day, isToday]);

  const allIncidents = useMemo(() => (calls ? groupIncidents(calls).map(describe) : []), [calls]);
  // Every station heard that day, busiest first, plus any picked that had nothing.
  const stationList = useMemo(() => {
    const n = new Map<string, number>();
    for (const r of allIncidents) for (const ch of r.channels) n.set(ch, (n.get(ch) ?? 0) + 1);
    for (const st of stations) if (!n.has(st)) n.set(st, 0);
    return [...n].sort((a, b) => b[1] - a[1] || a[0].localeCompare(b[0]));
  }, [allIncidents, stations]);
  const incidents = useMemo(
    () => (stations.length ? allIncidents.filter(r => r.channels.some(ch => stations.includes(ch))) : allIncidents),
    [allIncidents, stations],
  );
  const shown = useMemo(() => {
    const q = query.trim().toLowerCase();
    const list = incidents.filter(r => (groups.size === 0 || groups.has(r.group)) && (!q || r.search.includes(q)));
    return list.sort((a, b) => (order === 'newest' ? b.start - a.start : a.start - b.start));
  }, [incidents, groups, query, order]);

  const counts = useMemo(() => {
    const byGroup = { fire: 0, medical: 0, police: 0, other: 0 } as Record<CallGroup, number>;
    for (const r of incidents) byGroup[r.group]++;
    const units = new Set(incidents.flatMap(r => r.units));
    const open = incidents.filter(r => r.status && !isClosed(r.status)).length;
    const withStatus = incidents.filter(r => r.status).length;
    return { byGroup, units: units.size, open, withStatus, calls: incidents.reduce((n, r) => n + r.calls.length, 0) };
  }, [incidents]);

  const onPlay = useCallback((c: MapCall) => {
    if (audio.playingId === c.id) { audio.stop(); return; }
    if (c.audio_path) void audio.playRawAudio(c.id, c.audio_path, c.duration ?? undefined, `${c.alphaTag} · ${clock(c.timestamp)}`);
  }, [audio]);

  const toggleGroup = (g: CallGroup) => setGroups(prev => {
    const next = new Set(prev);
    if (next.has(g)) next.delete(g); else next.add(g);
    return next;
  });

  const aiOff = caps && !(caps.supported && caps.enabled);

  return (
    // The app's body never scrolls; the report scrolls within its content pane.
    <Box data-testid="report-scroll" sx={{ height: embedded ? '100%' : '100dvh', minHeight: 0, width: '100%', overflowY: 'auto', bgcolor: 'background.default', color: 'text.primary', pb: audio.nowPlaying ? 10 : 4,
      // Printing uses the light print theme (see ReportPage); keep the colour coding on paper.
      '@media print': { '& .no-print': { display: 'none !important' }, pb: 0, height: 'auto', overflow: 'visible', WebkitPrintColorAdjust: 'exact', printColorAdjust: 'exact' } }}>
      {/* Printing runs past one screen, so the body's fixed height and hidden overflow are lifted. */}
      <GlobalStyles styles={{ '@media print': { 'html, body, #root': { height: 'auto !important', overflow: 'visible !important', background: '#fff !important' } } }} />
      {/* Title bar */}
      <Box className="no-print" sx={{ position: 'sticky', top: 0, zIndex: 2, bgcolor: 'surface.surface', borderBottom: '1px solid', borderColor: 'surface.border',
        px: { xs: 1, md: 3 }, py: 1, display: 'flex', alignItems: 'center', gap: { xs: 0.5, sm: 1.5 } }}>
        <SummarizeIcon sx={{ color: 'primary.main' }} />
        <Typography sx={{ fontWeight: 800, letterSpacing: '0.14em', fontSize: '0.85rem', color: 'primary.main', display: { xs: 'none', sm: 'block' } }}>DAILY REPORT</Typography>
        <Tooltip title="The daily report is experimental: it is built from AI summaries, which can be wrong, and it may change.">
          <Chip label="Experimental" size="small" variant="outlined" color="warning"
            sx={{ height: 22, fontSize: '0.6875rem', fontWeight: 700, letterSpacing: '0.06em', textTransform: 'uppercase', flexShrink: 0 }} />
        </Tooltip>
        <Box sx={{ flex: 1 }} />
        <Select multiple size="small" displayEmpty value={stations} onChange={e => setStations(typeof e.target.value === 'string' ? e.target.value.split(',') : e.target.value)}
          inputProps={{ 'aria-label': 'Stations' }}
          renderValue={v => (v.length === 0 ? 'All stations' : v.length === 1 ? v[0] : `${v.length} stations`)}
          sx={{ minWidth: { xs: 0, sm: 170 }, maxWidth: { xs: 130, sm: 240 }, fontSize: '0.85rem', '& .MuiSelect-select': { py: 0.6 } }}
          MenuProps={{ slotProps: { paper: { sx: { maxHeight: 420 } } } }}>
          {stationList.length === 0 && <MenuItem disabled>No stations this day</MenuItem>}
          {stationList.map(([name, count]) => (
            <MenuItem key={name} value={name} dense>
              <Checkbox size="small" checked={stations.includes(name)} sx={{ p: 0.5, mr: 1 }} />
              <ListItemText primary={name} />
              <Typography sx={{ fontFamily: MONO, fontSize: '0.75rem', color: 'text.disabled', ml: 2 }}>{count}</Typography>
            </MenuItem>
          ))}
        </Select>
        <Box sx={{ display: 'flex', alignItems: 'center', gap: 0.5 }}>
          <IconButton size="small" onClick={() => setDay(d => addDays(d, -1))} aria-label="Previous day"><ChevronLeft /></IconButton>
          <TextField type="date" size="small" value={dayKey(day)} inputProps={{ 'aria-label': 'Report date', max: dayKey(new Date()) }}
            onChange={e => { const m = /^(\d{4})-(\d{2})-(\d{2})$/.exec(e.target.value); if (m) setDay(new Date(+m[1], +m[2] - 1, +m[3])); }}
            sx={{ width: { xs: 150, sm: 160 }, '& input': { fontFamily: MONO, fontSize: '0.85rem', py: 0.6 } }} />
          <IconButton size="small" onClick={() => setDay(d => addDays(d, 1))} disabled={isToday} aria-label="Next day"><ChevronRight /></IconButton>
          {!isToday && <Button size="small" onClick={() => setDay(startOfDay(new Date()))} sx={{ minWidth: 0 }}>Today</Button>}
        </Box>
        <Button size="small" variant="outlined" startIcon={<PrintIcon />} onClick={() => window.print()} sx={{ display: { xs: 'none', sm: 'inline-flex' } }}>Print</Button>
      </Box>

      <Box sx={{ maxWidth: 1180, mx: 'auto', px: { xs: 1.5, md: 3 }, pt: 3 }}>
        {stations.length > 0 && (
          <Box sx={{ display: 'flex', alignItems: 'center', gap: 1, flexWrap: 'wrap', mb: 0.5 }}>
            <Typography sx={{ fontSize: '0.85rem', fontWeight: 800, letterSpacing: '0.12em', textTransform: 'uppercase', color: 'primary.main' }}>
              {stations.join(' · ')}
            </Typography>
            <ButtonBase className="no-print" onClick={() => setStations([])}
              sx={{ fontSize: '0.72rem', color: 'text.secondary', px: 0.75, borderRadius: '6px', '&:hover': { color: 'text.primary', bgcolor: 'surface.raised' } }}>
              Show all stations
            </ButtonBase>
          </Box>
        )}
        <Typography component="h1" sx={{ fontSize: { xs: '1.6rem', md: '2.1rem' }, fontWeight: 800, lineHeight: 1.15 }}>
          {day.toLocaleDateString([], { weekday: 'long', month: 'long', day: 'numeric', year: 'numeric' })}
        </Typography>
        <Typography sx={{ color: 'text.secondary', fontSize: '0.9rem', mt: 0.25 }}>
          {calls == null ? 'Loading…' : `${incidents.length} incident${incidents.length === 1 ? '' : 's'} from ${counts.calls} analysed call${counts.calls === 1 ? '' : 's'}`}
          {isToday && calls != null && ' · so far today'}
        </Typography>

        {aiOff ? (
          <Box sx={{ mt: 6 }}>
            <EmptyState icon={<SummarizeIcon />} title="AI call analysis is off"
              hint="The report is built from AI summaries. Turn on AI analysis in Settings → Transcription, with a server that supports it." />
          </Box>
        ) : calls == null ? (
          <Box sx={{ display: 'grid', placeItems: 'center', py: 10 }}><CircularProgress /></Box>
        ) : incidents.length === 0 ? (
          <Box sx={{ mt: 6 }}>
            <EmptyState icon={<EventBusyIcon />} title={stations.length ? `No incidents for ${stations.join(', ')} this day` : 'No incidents this day'}
              hint={stations.length ? 'Try another day, or show all stations.' : 'Nothing was analysed as an incident. Try another day.'} />
          </Box>
        ) : (
          <>
            <Box sx={{ display: 'grid', gap: 1.25, mt: 2.5, gridTemplateColumns: { xs: 'repeat(2, minmax(0, 1fr))', sm: 'repeat(3, minmax(0, 1fr))', lg: 'repeat(6, minmax(0, 1fr))' } }}>
              <Tile label="Incidents" value={incidents.length} sub={counts.open ? `${counts.open} still open` : counts.withStatus ? 'all cleared' : undefined} />
              {GROUP_ORDER.map(g => <Tile key={g} label={CALL_GROUPS[g].label} value={counts.byGroup[g]} color={CALL_GROUPS[g].color} />)}
              <Tile label="Units" value={counts.units} sub={`${counts.calls} calls`} />
            </Box>
            <Box sx={{ mt: 1.25, '@media print': { mb: 2 } }}><HourChart incidents={incidents} day={day} /></Box>

            <Box className="no-print" sx={{ display: 'flex', alignItems: 'center', gap: 1, flexWrap: 'wrap', mt: 3, mb: 1.5 }}>
              <TextField size="small" placeholder="Search incidents, units, addresses…" value={query} onChange={e => setQuery(e.target.value)}
                sx={{ flex: '1 1 260px', maxWidth: 380 }}
                slotProps={{ input: { startAdornment: <InputAdornment position="start"><SearchIcon fontSize="small" /></InputAdornment> } }} />
              {GROUP_ORDER.map(g => {
                const on = groups.has(g);
                const color = CALL_GROUPS[g].color;
                return (
                  <ButtonBase key={g} onClick={() => toggleGroup(g)} aria-pressed={on}
                    sx={{ fontSize: '0.76rem', fontWeight: 600, px: 1.25, py: 0.5, borderRadius: 999, border: `1px solid ${on ? color : 'transparent'}`,
                      bgcolor: on ? alpha(color, 0.15) : 'surface.raised', color: on ? 'text.primary' : 'text.secondary', gap: 0.75 }}>
                    <Box sx={{ width: 8, height: 8, borderRadius: '2px', bgcolor: color }} />
                    {CALL_GROUPS[g].label} <Box component="span" sx={{ fontFamily: MONO, color: 'text.disabled' }}>{counts.byGroup[g]}</Box>
                  </ButtonBase>
                );
              })}
              <Box sx={{ flex: 1 }} />
              <SegmentedControl<Order> aria-label="Order" size="small" value={order} onChange={setOrder}
                segments={[{ value: 'newest', label: 'Newest first' }, { value: 'oldest', label: 'Oldest first' }]} />
            </Box>

            {shown.length === 0 ? (
              <EmptyState icon={<SearchIcon />} title="No incidents match" hint="Clear the search or the filters." />
            ) : (
              <Box sx={{ display: 'flex', flexDirection: 'column', gap: 1.25 }}>
                {shown.map(r => <IncidentCard key={r.inc.id} r={r} playingId={audio.playingId} onPlay={onPlay} />)}
              </Box>
            )}
          </>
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
    </Box>
  );
}
