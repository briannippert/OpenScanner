import LinkQuality from '../common/LinkQuality';
import { useScanGroups } from '../../hooks/useScanGroups';
import { GroupMuteButton, MuteButton } from '../channels/LiveMute';
import { SoloButton } from '../channels/Solo';
import { SoloContext } from '../channels/SoloContext';
/** Ops layout: one dense row per channel, with service filters, live state, 24h calls, Hold and Avoid. */
import { memo, useContext, useMemo, useState } from 'react';
import { Box, ButtonBase, IconButton, ListItemIcon, ListItemText, Menu, MenuItem, Tooltip, Typography } from '@mui/material';
import { alpha } from '@mui/material/styles';
import EditIcon from '@mui/icons-material/Edit';
import ExpandMoreIcon from '@mui/icons-material/ExpandMore';
import ChevronRightIcon from '@mui/icons-material/ChevronRight';
import PanTool from '@mui/icons-material/PanTool';
import Block from '@mui/icons-material/Block';
import RadioIcon from '@mui/icons-material/Radio';
import HearingIcon from '@mui/icons-material/Hearing';
import Headphones from '@mui/icons-material/Headphones';
import MoreHorizIcon from '@mui/icons-material/MoreHoriz';
import { canMonitor, MONITOR_SECONDS } from '../../hooks/useMonitor';
import type { Channel } from '../../types';
import { isOnRadio, receiverLabeler } from '../../lib/receivers';
import { srcLabel, tgLabel, type NameFor } from '../../lib/aliasLabels';
import { accent, status, surface, text, TOUCH, typography } from '../../theme/tokens';
import EmptyState from '../common/EmptyState';
import PanelSkeleton from '../common/PanelSkeleton';
import { ago, channelService, SERVICE_COLOR, type ChannelActivity, type ChannelService } from './opsData';
import { Label, ModeChip, Panel, SignalBar } from './OpsParts';

interface Props {
  rows: ChannelActivity[];
  loaded: boolean;
  nameFor?: NameFor;
  onHold: (c: Channel) => void;
  onToggleAvoid: (c: Channel) => void;
  onEdit: () => void;
  /** Frequency whose squelch is held open, if any. */
  monitoring?: number | null;
  onMonitor?: (c: Channel) => void;
}

const MONO = typography.mono;
const EXPANDED_KEY = 'opsExpandedGroups';

function savedExpanded(): Set<number> {
  try {
    const ids: unknown = JSON.parse(localStorage.getItem(EXPANDED_KEY) ?? '[]');
    return new Set(Array.isArray(ids) ? ids.filter((id): id is number => typeof id === 'number') : []);
  } catch { return new Set(); }
}

type ServiceFilter = 'all' | ChannelService;

const SERVICE_FILTERS: { id: ServiceFilter; label: string }[] = [
  { id: 'all', label: 'All' },
  { id: 'pd', label: 'PD' },
  { id: 'fire', label: 'Fire' },
  { id: 'ems', label: 'EMS' },
  { id: 'ops', label: 'Ops' },
];

const LiveBars = () => (
  <Box aria-hidden sx={{ display: 'flex', alignItems: 'flex-end', gap: '1.5px', height: 11 }}>
    {[45, 90, 60, 100, 70, 50].map((h, i) => (
      <Box
        key={i}
        sx={{
          width: 2.5,
          height: `${h}%`,
          borderRadius: '1px',
          bgcolor: accent.main,
          animation: `pulse ${0.45 + (i % 3) * 0.15}s ${i * 0.08}s infinite alternate`,
        }}
      />
    ))}
  </Box>
);

interface RowProps {
  r: ChannelActivity;
  /** What listens to the channel, when that differs within the list. */
  receiver?: string;
  nameFor?: NameFor;
  onHold: (c: Channel) => void;
  onToggleAvoid: (c: Channel) => void;
  monitoring: boolean;
  onMonitor?: (c: Channel) => void;
}

function ChannelRowInner({ r, receiver, nameFor, onHold, onToggleAvoid, monitoring, onMonitor }: RowProps) {
  const c = r.channel;
  const svc = channelService(c);
  const svcColor = SERVICE_COLOR[svc];
  const { solo, toggleSolo } = useContext(SoloContext);
  const soloed = solo?.id === c.id && c.id != null;
  const pinnedActions = soloed || r.active || r.held || c.avoid || c.effectiveMuted || monitoring;
  const [menuAnchor, setMenuAnchor] = useState<HTMLElement | null>(null);
  const choose = (action: () => void) => () => { setMenuAnchor(null); action(); };
  const monitorable = onMonitor && !isOnRadio(c) && canMonitor(c.mode);
  const talking = r.active && (r.live?.sourceID != null || r.live?.targetID != null);

  return (
    <Box data-testid="ops-channel" sx={{
      display: 'grid', gridTemplateColumns: '3px minmax(0, 1fr) auto', gap: 1, alignItems: 'center',
      px: 1, py: 0.75, borderRadius: '8px', opacity: c.avoid ? 0.6 : 1,
      border: '1px solid',
      borderColor: r.held ? alpha(status.warn, 0.35) : r.active ? alpha(accent.main, 0.28) : 'transparent',
      background: r.held
        ? `linear-gradient(90deg, ${alpha(status.warn, 0.1)}, ${alpha(status.warn, 0.02)})`
        : r.active
          ? `linear-gradient(90deg, ${alpha(accent.main, 0.1)}, ${alpha(accent.main, 0.02)})`
          : 'transparent',
      position: 'relative',
      '&:hover': { bgcolor: surface.raised, borderColor: r.active ? alpha(accent.main, 0.35) : surface.border },
      '&:hover .ch-actions, &:focus-within .ch-actions': { opacity: 1 },
    }}>
      <Box sx={{ width: 3, height: 26, borderRadius: '3px', bgcolor: c.avoid ? surface.borderStrong : svcColor }} />

      <Box sx={{ minWidth: 0 }}>
        <Box sx={{ display: 'flex', alignItems: 'center', gap: 0.75, minWidth: 0 }}>
          {/* Wraps rather than clips: names are long in some fonts, and fonts differ between devices. */}
          <Typography data-channel-name title={c.description || c.alphaTag} sx={{
            fontSize: '0.8rem', fontWeight: 600, lineHeight: 1.35, color: r.held ? status.warn : text.primary, minWidth: 0,
            display: '-webkit-box', WebkitLineClamp: 2, WebkitBoxOrient: 'vertical', overflow: 'hidden', overflowWrap: 'anywhere',
          }}>
            {c.alphaTag}
          </Typography>
          <ModeChip mode={c.mode} />
        </Box>
        <Box sx={{ display: 'flex', alignItems: 'center', gap: 0.75, minWidth: 0 }}>
          <Tooltip title={r.active ? 'Receiving now' : `Last heard ${ago(r.lastHeard)} ago · ${r.count} calls in 24h`}>
            <Typography component="div" sx={{ fontFamily: MONO, fontSize: '0.6875rem', color: text.secondary, flex: 1, minWidth: 0 }} noWrap>
              <Box component="span" sx={r.active ? { color: accent.main, fontWeight: 700 } : undefined}>{r.active ? 'LIVE' : ago(r.lastHeard)}</Box>
              {' · '}{c.frequency.toFixed(4)}{r.held ? ' · held' : c.avoid ? ' · avoided' : ''}{receiver && ` · ${receiver}`}
            </Typography>
          </Tooltip>
          {r.live?.quality ? <LinkQuality quality={r.live.quality} /> : r.active ? <LiveBars /> : <SignalBar value={r.signal} width={32} />}
        </Box>
        {talking && (
          <Typography sx={{ fontFamily: MONO, fontSize: '0.6875rem', color: text.secondary }} noWrap>
            <span style={{ color: status.warn }}>{srcLabel(nameFor, r.live?.sourceID, c.alphaTag, c.frequency)}</span>
            {' → '}<span style={{ color: status.info }}>{tgLabel(nameFor, r.live?.targetID, c.alphaTag, c.frequency)}</span>
          </Typography>
        )}
      </Box>

      <Box className="ch-actions" sx={{ display: 'flex', opacity: pinnedActions ? 1 : 0.7, transition: 'opacity 120ms ease', [TOUCH]: { opacity: 1 } }}>
        {/* These live in the menu, but one that is on stays in view, so a click turns it off. */}
        {monitoring && onMonitor && (
          <Tooltip title="Stop monitoring">
            <IconButton size="small" onClick={() => onMonitor(c)} sx={{ p: 0.35 }} aria-pressed aria-label={`Stop monitoring ${c.alphaTag}`}>
              <HearingIcon sx={{ fontSize: 15, color: status.info }} />
            </IconButton>
          </Tooltip>
        )}
        {soloed && <SoloButton channel={c} />}
        {c.avoid && (
          <Tooltip title="Stop avoiding">
            <IconButton size="small" onClick={() => onToggleAvoid(c)} sx={{ p: 0.35 }} aria-pressed aria-label={`Stop avoiding ${c.alphaTag}`}>
              <Block sx={{ fontSize: 15, color: status.error }} />
            </IconButton>
          </Tooltip>
        )}
        <Tooltip title={r.held ? 'Resume scanning' : 'Hold'}>
          <IconButton size="small" onClick={() => onHold(c)} sx={{ p: 0.35 }} aria-pressed={r.held}
            aria-label={`${r.held ? 'Resume scanning from' : 'Hold'} ${c.alphaTag}`}>
            <PanTool sx={{ fontSize: 14, color: r.held ? status.warn : text.secondary }} />
          </IconButton>
        </Tooltip>
        <MuteButton channel={c} />
        <IconButton size="small" onClick={e => setMenuAnchor(e.currentTarget)} sx={{ p: 0.35 }} title="More"
          aria-haspopup="menu" aria-expanded={!!menuAnchor} aria-label={`More actions for ${c.alphaTag}`}>
          <MoreHorizIcon sx={{ fontSize: 17, color: text.secondary }} />
        </IconButton>
        {menuAnchor && (
          <Menu anchorEl={menuAnchor} open onClose={() => setMenuAnchor(null)}>
            {monitorable && (
              <MenuItem onClick={choose(() => onMonitor(c))}>
                <ListItemIcon><HearingIcon fontSize="small" /></ListItemIcon>
                <ListItemText primary={monitoring ? 'Stop monitoring' : 'Monitor'}
                  secondary={monitoring ? undefined : `Opens the squelch for ${MONITOR_SECONDS}s, not recorded`} />
              </MenuItem>
            )}
            {c.id != null && (
              <MenuItem onClick={choose(() => toggleSolo(c))}>
                <ListItemIcon><Headphones fontSize="small" /></ListItemIcon>
                <ListItemText primary={soloed ? 'Stop soloing' : 'Solo'} secondary={soloed ? undefined : 'Only you hear the change'} />
              </MenuItem>
            )}
            <MenuItem onClick={choose(() => onToggleAvoid(c))}>
              <ListItemIcon><Block fontSize="small" /></ListItemIcon>
              <ListItemText primary={c.avoid ? 'Stop avoiding' : 'Avoid'} secondary={c.avoid ? undefined : 'Leaves the channel out of the scan'} />
            </MenuItem>
          </Menu>
        )}
      </Box>
    </Box>
  );
}

/** Whether two versions of a channel's row look the same. */
const sameRow = (a: ChannelActivity, b: ChannelActivity) =>
  a.channel === b.channel && a.active === b.active && a.held === b.held &&
  Math.round(a.signal) === Math.round(b.signal) && a.lastHeard === b.lastHeard && a.count === b.count &&
  a.live?.quality?.checks === b.live?.quality?.checks && a.live?.quality?.errors === b.live?.quality?.errors &&
  a.live?.quality?.ldu2Checks === b.live?.quality?.ldu2Checks && a.live?.quality?.ldu2Errors === b.live?.quality?.ldu2Errors &&
  a.live?.sourceID === b.live?.sourceID && a.live?.targetID === b.live?.targetID;

/**
 * The list gets new rows on every scanner update (up to 10 a second). A row re-renders
 * only when something it shows changed, so idle channels stay put, and the list itself
 * only when some row did.
 */
const ChannelRow = memo(ChannelRowInner, (a, b) =>
  sameRow(a.r, b.r) && a.receiver === b.receiver &&
  a.nameFor === b.nameFor && a.onHold === b.onHold && a.onToggleAvoid === b.onToggleAvoid &&
  a.monitoring === b.monitoring && a.onMonitor === b.onMonitor);

function OpsChannelList({ rows, loaded, nameFor, onHold, onToggleAvoid, onEdit, monitoring, onMonitor }: Props) {
  const { groups, groupError, changeGroup } = useScanGroups();
  const [expanded, setExpanded] = useState(savedExpanded);
  const toggleGroup = (id: number) => {
    const next = new Set(expanded);
    if (!next.delete(id)) next.add(id);
    setExpanded(next);
    try { localStorage.setItem(EXPANDED_KEY, JSON.stringify([...next])); } catch { /* storage unavailable */ }
  };
  const [svcFilter, setSvcFilter] = useState<ServiceFilter>('all');
  const live = rows.filter(r => r.active).length;
  const receiverOf = receiverLabeler(rows.map(r => r.channel));

  const presentServices = useMemo(() => {
    const s = new Set<ChannelService>();
    for (const r of rows) s.add(channelService(r.channel));
    return s;
  }, [rows]);

  const visibleRows = useMemo(
    () => (svcFilter === 'all' ? rows : rows.filter(r => channelService(r.channel) === svcFilter)),
    [rows, svcFilter],
  );

  return (
    <Panel sx={{ display: 'flex', flexDirection: 'column', minHeight: 0, flex: 1, p: 0, overflow: 'hidden' }}>
      <Box sx={{ px: 1.25, pt: 1, pb: presentServices.size > 1 ? 0.5 : 0.25, borderBottom: `1px solid ${surface.border}` }}>
        <Label right={
          <Tooltip title="Manage channels">
            <IconButton size="small" onClick={onEdit} aria-label="Manage channels" sx={{ p: 0.4 }}><EditIcon sx={{ fontSize: 16 }} /></IconButton>
          </Tooltip>
        }>
          Channels <span style={{ color: text.disabled, letterSpacing: 0 }}>· {rows.length}{live > 0 && <> · <span style={{ color: accent.main }}>{live} live</span></>}</span>
        </Label>

        {presentServices.size > 1 && (
          <Box role="group" aria-label="Filter channels by service" sx={{ display: 'flex', gap: 0.5, pb: 0.5, flexWrap: 'wrap' }}>
            {SERVICE_FILTERS.filter(f => f.id === 'all' || presentServices.has(f.id)).map(f => {
              const selected = svcFilter === f.id;
              return (
                <ButtonBase
                  key={f.id}
                  onClick={() => setSvcFilter(f.id)}
                  aria-pressed={selected}
                  sx={{
                    fontSize: '0.6875rem',
                    fontWeight: 600,
                    px: 1,
                    py: 0.3,
                    minHeight: 24,
                    [TOUCH]: { minHeight: 36, px: 1.5 },
                    borderRadius: '6px',
                    color: selected ? text.primary : text.secondary,
                    bgcolor: selected ? surface.raised : 'transparent',
                    border: '1px solid',
                    borderColor: selected ? surface.borderStrong : 'transparent',
                    '&:hover': { color: text.primary, bgcolor: alpha(surface.raised, 0.6) },
                  }}
                >
                  {f.label}
                </ButtonBase>
              );
            })}
          </Box>
        )}
      </Box>
      {/* The group boxes clip their corners, which lets a flex column shrink them: without flexShrink 0 a long list
          squashed every group to fit and never scrolled. */}
      <Box data-channel-scroll sx={{ overflowY: 'auto', flex: 1, p: 0.75, display: 'flex', flexDirection: 'column', gap: 0.35, '& > *': { flexShrink: 0 } }}>
        {groupError && <Typography role="alert" color="error" variant="caption">{groupError}</Typography>}
        {!loaded ? (
          <PanelSkeleton rows={6} rowHeight={40} />
        ) : visibleRows.length === 0 ? (
          <EmptyState icon={<RadioIcon />} title={rows.length === 0 ? 'No channels configured' : 'No matching channels'}
            hint={rows.length === 0 ? 'Use the edit button above to add frequencies.' : 'Switch the service filter above to see all channels.'} />
        ) : <>
          {groups.map(g => {
            const members = visibleRows.filter(r => r.channel.groupId === g.id);
            if (!members.length) return null;
            const open = expanded.has(g.id);
            const onAir = members.filter(r => r.active);
            const liveId = `ops-group-live-${g.id}`;
            return <Box key={g.id} sx={{ border: `1px solid ${surface.border}`, borderRadius: '8px', overflow: 'hidden', mb: 0.5 }}>
              <Box sx={{ display: 'flex', alignItems: 'center', bgcolor: surface.raised }}>
                <ButtonBase onClick={() => toggleGroup(g.id)}
                  aria-expanded={open} aria-label={`${open ? 'Collapse' : 'Expand'} ${g.name}`} aria-describedby={onAir.length ? liveId : undefined} sx={{ flex: 1, justifyContent: 'flex-start', gap: 0.5, px: 1, py: 1, minWidth: 0 }}>
                  {open ? <ExpandMoreIcon fontSize="small" /> : <ChevronRightIcon fontSize="small" />}
                  <Box sx={{ minWidth: 0, textAlign: 'left' }}>
                    <Box sx={{ display: 'flex', alignItems: 'baseline', gap: 0.5 }}>
                      <Typography noWrap sx={{ fontSize: '0.8rem', fontWeight: 700 }}>{g.name}</Typography>
                      <Typography sx={{ fontSize: '0.6875rem', color: text.secondary }}>{members.length}</Typography>
                    </Box>
                    {onAir.length > 0 && (
                      <Typography id={liveId} noWrap sx={{ fontSize: '0.7rem', fontWeight: 600, color: accent.main }}>
                        {onAir.length} live{!open && `: ${onAir.map(r => r.channel.alphaTag).join(', ')}`}
                      </Typography>
                    )}
                  </Box>
                </ButtonBase>
                <GroupMuteButton group={g} />
                <Tooltip title={g.avoid ? 'Stop avoiding group' : 'Avoid group'}><IconButton size="small" aria-label={`${g.avoid ? 'Stop avoiding' : 'Avoid'} group ${g.name}`} aria-pressed={g.avoid} onClick={() => void changeGroup('PUT', { ...g, avoid: !g.avoid })}><Block sx={{ fontSize: 17, color: g.avoid ? status.error : text.secondary }} /></IconButton></Tooltip>
              </Box>
              {open && <Box sx={{ p: 0.5 }}>{members.map(r => <ChannelRow key={r.channel.id ?? r.channel.frequency} r={r} receiver={receiverOf?.(r.channel)} nameFor={nameFor} onHold={onHold} onToggleAvoid={onToggleAvoid} monitoring={monitoring != null && Math.abs(monitoring - r.channel.frequency) < 0.0001} onMonitor={onMonitor} />)}</Box>}
            </Box>;
          })}
          {visibleRows.filter(r => !groups.some(g => g.id === r.channel.groupId)).map(r => <ChannelRow key={r.channel.id ?? r.channel.frequency} r={r} receiver={receiverOf?.(r.channel)} nameFor={nameFor} onHold={onHold} onToggleAvoid={onToggleAvoid} monitoring={monitoring != null && Math.abs(monitoring - r.channel.frequency) < 0.0001} onMonitor={onMonitor} />)}
        </>}
      </Box>
    </Panel>
  );
}

export default memo(OpsChannelList, ({ rows: a, ...before }, { rows: b, ...after }) =>
  (Object.keys(after) as (keyof typeof after)[]).every(k => before[k] === after[k]) &&
  a.length === b.length && a.every((r, i) => sameRow(r, b[i])));
