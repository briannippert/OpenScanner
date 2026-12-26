import React, { memo, useEffect, useMemo, useRef, useState } from 'react';
import { Dialog, Box, TextField, List, ListItemButton, Typography, InputAdornment } from '@mui/material';
import { alpha } from '@mui/material/styles';
import SearchIcon from '@mui/icons-material/Search';
import RadioIcon from '@mui/icons-material/Radio';
import PlayArrowIcon from '@mui/icons-material/PlayArrow';
import SkipNextIcon from '@mui/icons-material/SkipNext';
import SettingsIcon from '@mui/icons-material/Settings';
import NotificationsActiveIcon from '@mui/icons-material/NotificationsActive';
import BadgeIcon from '@mui/icons-material/Badge';
import EditIcon from '@mui/icons-material/Edit';
import MonitorIcon from '@mui/icons-material/Monitor';
import FullscreenIcon from '@mui/icons-material/Fullscreen';
import CrisisAlertIcon from '@mui/icons-material/CrisisAlert';
import MapIcon from '@mui/icons-material/Map';
import SummarizeIcon from '@mui/icons-material/Summarize';
import InsightsIcon from '@mui/icons-material/Insights';
import BugReportIcon from '@mui/icons-material/BugReport';
import SystemUpdateIcon from '@mui/icons-material/SystemUpdate';
import DashboardIcon from '@mui/icons-material/Dashboard';
import ArticleIcon from '@mui/icons-material/Article';
import TuneIcon from '@mui/icons-material/Tune';
import KeyboardIcon from '@mui/icons-material/Keyboard';
import type { CallLog, Channel } from '../../types';
import { isDesktopApp } from '../../lib/desktop';
import { SETTINGS_INDEX, SETTINGS_PAGES, type SettingsSection } from '../settings/settingsSections';
import { sameFrequency } from '../../lib/frequency';

const SETTINGS_SECTION = 'Settings';

interface Command {
  id: string;
  label: string;
  hint?: string;
  section: string;
  icon: React.ReactNode;
  keywords: string;
  run: () => void;
}

interface Props {
  open: boolean;
  onClose: () => void;
  channels: Channel[];
  manualHold?: number;
  onHold: (ch: Channel) => void;
  onResume: () => void;
  onSkip: () => void;
  onOpenSettings: () => void;
  /** Opens Settings on a page, pointing out one setting there if given. */
  onOpenSettingsAt: (section: SettingsSection, setting?: string) => void;
  /** False when the only receiver is a radio: Settings has no tuner page then. */
  hasSdr?: boolean;
  onOpenShortcuts: () => void;
  onOpenFireTones: () => void;
  onOpenChannels: () => void;
  onOpenAliases: () => void;
  onOpenStats: () => void;
  /** Hidden when undefined (the receiver isn't an SDR). */
  onOpenDebug?: () => void;
  onOpenSystemDebug: () => void;
  onOpenUpdate: () => void;
  onToggleFullscreen: () => void;
  onOpenLiveOps: () => void;
  onOpenTransmission: (id: string) => void;
  /** Opens the call map in the app; the command is hidden when undefined (AI off). */
  onOpenMap?: () => void;
  /** Opens the live incident board; hidden when undefined (AI off). */
  onOpenIncidents?: () => void;
  /** Opens the daily AI report in the app; hidden when undefined (AI off). */
  onOpenReport?: () => void;
}

const CommandPalette: React.FC<Props> = ({
  open, onClose, channels, manualHold, onHold, onResume, onSkip,
  onOpenSettings, onOpenSettingsAt, hasSdr = true, onOpenShortcuts, onOpenFireTones, onOpenChannels, onOpenAliases, onOpenStats, onOpenDebug, onOpenSystemDebug, onOpenUpdate, onToggleFullscreen, onOpenLiveOps, onOpenTransmission, onOpenMap, onOpenIncidents, onOpenReport,
}) => {
  const [query, setQuery] = useState('');
  const [active, setActive] = useState(0);
  const listRef = useRef<HTMLUListElement>(null);
  const [recordings, setRecordings] = useState<CallLog[]>([]);
  const [searching, setSearching] = useState(false);
  const [searchFailed, setSearchFailed] = useState(false);

  // Reset query + selection whenever the palette opens/closes — adjust state
  // during render on the changed prop (React's pattern) rather than in an effect.
  const [prevOpen, setPrevOpen] = useState(open);
  if (open !== prevOpen) {
    setPrevOpen(open);
    setQuery('');
    setActive(0);
  }

  const commands = useMemo<Command[]>(() => {
    const run = (fn: () => void) => () => { fn(); onClose(); };
    const channelCmds: Command[] = channels.map(ch => {
      const held = sameFrequency(manualHold, ch.frequency);
      return {
        id: `ch-${ch.frequency}`,
        label: held ? `Resume from ${ch.alphaTag}` : `Hold ${ch.alphaTag}`,
        hint: `${ch.frequency} MHz`,
        section: 'Channels',
        icon: <RadioIcon fontSize="small" />,
        keywords: `${ch.alphaTag} ${ch.description} ${ch.frequency} hold`,
        run: run(() => onHold(ch)),
      };
    });
    const actionCmds: Command[] = [
      { id: 'live', label: 'Open Live Ops', section: 'Actions', icon: <DashboardIcon fontSize="small" />, keywords: 'live dashboard scanner operations', run: run(onOpenLiveOps) },
      { id: 'resume', label: 'Resume scanning', section: 'Actions', icon: <PlayArrowIcon fontSize="small" />, keywords: 'resume scan run', run: run(onResume) },
      { id: 'skip', label: 'Skip current transmission', section: 'Actions', icon: <SkipNextIcon fontSize="small" />, keywords: 'skip next avoid', run: run(onSkip) },
      { id: 'channels', label: 'Manage channels', section: 'Actions', icon: <EditIcon fontSize="small" />, keywords: 'channels edit manage add', run: run(onOpenChannels) },
      { id: 'firetones', label: 'Fire tone-outs', section: 'Actions', icon: <NotificationsActiveIcon fontSize="small" />, keywords: 'fire tone out alerts', run: run(onOpenFireTones) },
      { id: 'aliases', label: 'Manage radio aliases', section: 'Actions', icon: <BadgeIcon fontSize="small" />, keywords: 'alias name src tg talkgroup unit id', run: run(onOpenAliases) },
      { id: 'stats', label: 'Statistics', section: 'Actions', icon: <InsightsIcon fontSize="small" />, keywords: 'stats statistics heatmap activity busiest airtime charts', run: run(onOpenStats) },
      ...(onOpenMap ? [{ id: 'map', label: 'Open call map', section: 'Actions', icon: <MapIcon fontSize="small" />, keywords: 'map incidents heat calls location ai', run: run(onOpenMap) }] : []),
      ...(onOpenIncidents ? [{ id: 'incidents', label: 'Open incidents', section: 'Actions', icon: <CrisisAlertIcon fontSize="small" />, keywords: 'incidents cad dispatch board active units status ai', run: run(onOpenIncidents) }] : []),
      ...(onOpenReport ? [{ id: 'report', label: 'Open daily report (experimental)', section: 'Actions', icon: <SummarizeIcon fontSize="small" />, keywords: 'report daily summary incidents ai digest follow-ups', run: run(onOpenReport) }] : []),
      { id: 'settings', label: 'Open settings', section: 'Actions', icon: <SettingsIcon fontSize="small" />, keywords: 'settings preferences storage', run: run(onOpenSettings) },
      ...(onOpenDebug ? [{ id: 'debug', label: 'RF spectrum debug', section: 'Actions', icon: <MonitorIcon fontSize="small" />, keywords: 'rf spectrum debug waterfall', run: run(onOpenDebug) }] : []),
      { id: 'systemDebug', label: 'System debug', section: 'Actions', icon: <BugReportIcon fontSize="small" />, keywords: 'system debug diagnostics cpu memory temperature services support package logs', run: run(onOpenSystemDebug) },
      { id: 'update', label: 'Software update', section: 'Actions', icon: <SystemUpdateIcon fontSize="small" />, keywords: 'software update upgrade version release beta stable about', run: run(onOpenUpdate) },
      { id: 'fullscreen', label: 'Toggle fullscreen', section: 'Actions', icon: <FullscreenIcon fontSize="small" />, keywords: 'fullscreen full screen', run: run(onToggleFullscreen) },
      { id: 'shortcuts', label: 'Keyboard shortcuts', section: 'Actions', icon: <KeyboardIcon fontSize="small" />, keywords: 'keys help hotkeys', run: run(onOpenShortcuts) },
    ];
    const settingCmds: Command[] = SETTINGS_INDEX
      .filter(s => (!s.ai || onOpenIncidents) && (hasSdr || s.section !== 'radios') && !(isDesktopApp() && s.section === 'power'))
      .map(s => ({
        id: `setting-${s.section}-${s.setting ?? ''}`,
        label: s.setting ?? `${SETTINGS_PAGES[s.section]} settings`,
        hint: s.setting && SETTINGS_PAGES[s.section],
        section: SETTINGS_SECTION,
        icon: <TuneIcon fontSize="small" />,
        keywords: `${SETTINGS_PAGES[s.section]} settings ${s.keywords}`,
        run: run(() => onOpenSettingsAt(s.section, s.setting)),
      }));
    return [...actionCmds, ...channelCmds, ...settingCmds];
  }, [onOpenSettingsAt, hasSdr, onOpenShortcuts, channels, manualHold, onHold, onResume, onSkip, onOpenChannels, onOpenFireTones, onOpenAliases, onOpenStats, onOpenSettings, onOpenDebug, onOpenSystemDebug, onOpenUpdate, onToggleFullscreen, onOpenLiveOps, onOpenMap, onOpenIncidents, onOpenReport, onClose]);

  const filtered = useMemo(() => {
    const q = query.trim().toLowerCase();
    // Settings are many, so they appear only once something is typed.
    if (!q) return commands.filter(c => c.section !== SETTINGS_SECTION);
    const words = q.split(/\s+/);
    return commands.filter(c => {
      const text = `${c.label} ${c.keywords}`.toLowerCase();
      return words.every(w => text.includes(w));
    });
  }, [commands, query]);

  const searchTerm = query.trim();
  useEffect(() => {
    if (!open || searchTerm.length < 2) return;
    const controller = new AbortController();
    const timer = window.setTimeout(async () => {
      try {
        const response = await fetch(`/api/transmissions?q=${encodeURIComponent(searchTerm)}&limit=8`, { signal: controller.signal });
        if (!response.ok) throw new Error(`Search failed: ${response.status}`);
        const page = await response.json() as { items: CallLog[] };
        if (!controller.signal.aborted) {
          setRecordings(page.items);
          setSearching(false);
        }
      } catch {
        if (!controller.signal.aborted) {
          setSearchFailed(true);
          setSearching(false);
        }
      }
    }, 250);
    return () => { window.clearTimeout(timer); controller.abort(); };
  }, [open, searchTerm]);

  const [previousSearch, setPreviousSearch] = useState({ open, searchTerm });
  if (previousSearch.open !== open || previousSearch.searchTerm !== searchTerm) {
    setPreviousSearch({ open, searchTerm });
    setRecordings([]);
    setSearching(open && searchTerm.length >= 2);
    setSearchFailed(false);
  }

  const results = useMemo<Command[]>(() => searchTerm.length < 2 ? filtered : [
    ...filtered,
    ...recordings.map(log => {
      const transcript = log.transcription?.replace(/\s+/g, ' ').trim() ?? '';
      const match = transcript.toLowerCase().indexOf(searchTerm.toLowerCase());
      const start = Math.max(0, match - 45);
      const excerpt = transcript ? `${start > 0 ? '…' : ''}${transcript.slice(start, start + 110)}${transcript.length > start + 110 ? '…' : ''}` : log.description;
      return {
        id: `recording-${log.id}`,
        label: `${log.alphaTag || `${log.frequency} MHz`} · ${excerpt}`,
        hint: new Date(log.timestamp).toLocaleString(),
        section: 'Recordings',
        icon: <ArticleIcon fontSize="small" />,
        keywords: '',
        run: () => { onOpenTransmission(log.id); onClose(); },
      };
    }),
  ], [filtered, recordings, searchTerm, onOpenTransmission, onClose]);

  // Keep the active item scrolled into view (DOM only, no state).
  useEffect(() => {
    const el = listRef.current?.querySelector(`[data-idx="${active}"]`);
    el?.scrollIntoView({ block: 'nearest' });
  }, [active]);

  const onKeyDown = (e: React.KeyboardEvent) => {
    if (e.key === 'ArrowDown') { e.preventDefault(); setActive(a => Math.min(a + 1, Math.max(0, results.length - 1))); }
    else if (e.key === 'ArrowUp') { e.preventDefault(); setActive(a => Math.max(a - 1, 0)); }
    else if (e.key === 'Enter') { e.preventDefault(); results[active]?.run(); }
  };

  let lastSection = '';

  return (
    <Dialog
      open={open}
      onClose={onClose}
      maxWidth="sm"
      fullWidth
      slotProps={{ paper: { sx: { position: 'fixed', top: 80, m: 0, borderRadius: 3 } } }}
    >
      <Box sx={{ p: 1.5, borderBottom: '1px solid', borderColor: 'surface.border' }}>
        <TextField
          autoFocus
          fullWidth
          variant="outlined"
          size="small"
          placeholder="Search calls, channels, settings…"
          value={query}
          onChange={(e) => { setQuery(e.target.value); setActive(0); }}
          onKeyDown={onKeyDown}
          slotProps={{ input: { startAdornment: <InputAdornment position="start"><SearchIcon sx={{ color: 'text.secondary' }} /></InputAdornment> } }}
        />
      </Box>
      <List ref={listRef} dense sx={{ maxHeight: 380, overflowY: 'auto', py: 0.5 }}>
        {results.length === 0 && !searching && (
          <Typography variant="body2" sx={{ p: 3, textAlign: 'center', color: 'text.secondary' }}>{searchFailed ? 'Could not search recordings' : 'No matching results'}</Typography>
        )}
        {results.map((c, i) => {
          const showSection = c.section !== lastSection;
          lastSection = c.section;
          return (
            <React.Fragment key={c.id}>
              {showSection && (
                <Typography variant="caption" sx={{ display: 'block', px: 2, pt: 1, pb: 0.5, color: 'text.disabled', fontWeight: 700, letterSpacing: 0.6, textTransform: 'uppercase' }}>
                  {c.section}
                </Typography>
              )}
              <ListItemButton
                data-idx={i}
                selected={i === active}
                onMouseEnter={() => setActive(i)}
                onClick={c.run}
                sx={{ mx: 1, borderRadius: 1.5, gap: 1.5, '&.Mui-selected': { bgcolor: (t) => alpha(t.palette.primary.main, 0.16) } }}
              >
                <Box sx={{ display: 'flex', color: 'primary.main' }}>{c.icon}</Box>
                <Box sx={{ flexGrow: 1, minWidth: 0 }}>
                  <Typography variant="body2" noWrap>{c.label}</Typography>
                </Box>
                {c.hint && (
                  <Typography variant="caption" sx={{ color: 'text.disabled', fontFamily: (t) => t.typography.mono.fontFamily }}>{c.hint}</Typography>
                )}
              </ListItemButton>
            </React.Fragment>
          );
        })}
        {searching && <Typography variant="body2" sx={{ p: 2, color: 'text.secondary' }}>Searching recordings…</Typography>}
        {searchFailed && results.length > 0 && <Typography variant="body2" sx={{ p: 2, color: 'error.main' }}>Could not search recordings</Typography>}
      </List>
    </Dialog>
  );
};

// Memoized: the app re-renders on every scanner state update, which rarely changes these props.
export default memo(CommandPalette);
