/** Ops layout: one dense row per channel, with live state, last heard, 24h calls, Hold and Avoid. */
import { memo } from 'react';
import { Box, IconButton, Tooltip, Typography } from '@mui/material';
import { alpha } from '@mui/material/styles';
import EditIcon from '@mui/icons-material/Edit';
import PanTool from '@mui/icons-material/PanTool';
import Block from '@mui/icons-material/Block';
import RadioIcon from '@mui/icons-material/Radio';
import HearingIcon from '@mui/icons-material/Hearing';
import { canMonitor, MONITOR_SECONDS } from '../../hooks/useMonitor';
import type { Channel } from '../../types';
import { isOnRadio, receiverLabeler } from '../../lib/receivers';
import { srcLabel, tgLabel, type NameFor } from '../../lib/aliasLabels';
import { accent, status, surface, text, typography } from '../../theme/tokens';
import EmptyState from '../common/EmptyState';
import PanelSkeleton from '../common/PanelSkeleton';
import { ago, type ChannelActivity } from './opsData';
import { Label, Led, ModeChip, Panel, SignalBar } from './OpsParts';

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
  return (
      <Box data-testid="ops-channel" sx={{
        display: 'grid', gridTemplateColumns: '10px minmax(0, 1fr) auto auto', gap: 1, alignItems: 'center',
        px: 0.75, py: 0.6, borderRadius: '6px', opacity: c.avoid ? 0.5 : 1,
        bgcolor: r.held ? alpha(status.warn, 0.08) : r.active ? alpha(accent.main, 0.06) : 'transparent',
        borderLeft: `2px solid ${r.held ? status.warn : r.active ? accent.main : 'transparent'}`,
        '&:hover': { bgcolor: surface.raised },
      }}>
        <Led on={r.active} />
        <Box sx={{ minWidth: 0 }}>
          <Box sx={{ display: 'flex', alignItems: 'center', gap: 0.75, minWidth: 0 }}>
            <Typography sx={{ fontSize: '0.8rem', fontWeight: 600, color: r.held ? status.warn : text.primary, minWidth: 0 }} noWrap title={c.description || c.alphaTag}>
              {c.alphaTag}
            </Typography>
            <ModeChip mode={c.mode} />
          </Box>
          <Typography sx={{ fontFamily: MONO, fontSize: '0.64rem', color: text.secondary }} noWrap>
            {c.frequency.toFixed(4)}{receiver && ` · ${receiver}`}
            {r.active && r.live?.sourceID != null ? (
              <> · <span style={{ color: status.warn }}>{srcLabel(nameFor, r.live.sourceID, c.alphaTag, c.frequency)}</span>
                {' → '}<span style={{ color: status.info }}>{tgLabel(nameFor, r.live.targetID, c.alphaTag, c.frequency)}</span></>
            ) : r.held ? ' · held' : c.avoid ? ' · avoided' : null}
          </Typography>
        </Box>
        <Box sx={{ display: 'flex', flexDirection: 'column', alignItems: 'flex-end', gap: 0.5 }}>
          <Tooltip title={r.active ? 'Receiving now' : `Last heard ${ago(r.lastHeard)} ago · ${r.count} calls in 24h`}>
            <Typography sx={{ fontFamily: MONO, fontSize: '0.64rem', color: r.active ? accent.main : text.secondary, lineHeight: 1, whiteSpace: 'nowrap' }}>
              {r.active ? 'LIVE' : ago(r.lastHeard)}
            </Typography>
          </Tooltip>
          <SignalBar value={r.signal} />
        </Box>
        <Box sx={{ display: 'flex' }}>
          {onMonitor && !isOnRadio(c) && canMonitor(c.mode) && (
            <Tooltip title={monitoring ? 'Stop monitoring' : `Monitor: open the squelch for ${MONITOR_SECONDS}s (not recorded)`}>
              <IconButton size="small" onClick={() => onMonitor(c)} sx={{ p: 0.4 }} aria-pressed={monitoring}
                aria-label={`${monitoring ? 'Stop monitoring' : 'Monitor'} ${c.alphaTag}`}>
                <HearingIcon sx={{ fontSize: 15, color: monitoring ? status.info : text.disabled }} />
              </IconButton>
            </Tooltip>
          )}
          <Tooltip title={r.held ? 'Resume scanning' : 'Hold'}>
            <IconButton size="small" onClick={() => onHold(c)} sx={{ p: 0.4 }} aria-pressed={r.held}
              aria-label={`${r.held ? 'Resume scanning from' : 'Hold'} ${c.alphaTag}`}>
              <PanTool sx={{ fontSize: 14, color: r.held ? status.warn : text.disabled }} />
            </IconButton>
          </Tooltip>
          <Tooltip title={c.avoid ? 'Stop avoiding' : 'Avoid'}>
            <IconButton size="small" onClick={() => onToggleAvoid(c)} sx={{ p: 0.4 }} aria-pressed={c.avoid}
              aria-label={`${c.avoid ? 'Stop avoiding' : 'Avoid'} ${c.alphaTag}`}>
              <Block sx={{ fontSize: 15, color: c.avoid ? status.error : text.disabled }} />
            </IconButton>
          </Tooltip>
        </Box>
      </Box>
  );
}

/**
 * The list gets new rows on every scanner update (up to 10 a second). A row re-renders
 * only when something it shows changed, so idle channels stay put.
 */
const ChannelRow = memo(ChannelRowInner, (a, b) =>
  a.r.channel === b.r.channel && a.receiver === b.receiver && a.r.active === b.r.active && a.r.held === b.r.held &&
  Math.round(a.r.signal) === Math.round(b.r.signal) && a.r.lastHeard === b.r.lastHeard && a.r.count === b.r.count &&
  a.r.live?.sourceID === b.r.live?.sourceID && a.r.live?.targetID === b.r.live?.targetID &&
  a.nameFor === b.nameFor && a.onHold === b.onHold && a.onToggleAvoid === b.onToggleAvoid &&
  a.monitoring === b.monitoring && a.onMonitor === b.onMonitor);

function OpsChannelList({ rows, loaded, nameFor, onHold, onToggleAvoid, onEdit, monitoring, onMonitor }: Props) {
  const live = rows.filter(r => r.active).length;
  const receiverOf = receiverLabeler(rows.map(r => r.channel));
  return (
    <Panel sx={{ display: 'flex', flexDirection: 'column', minHeight: 0, flex: 1, p: 0 }}>
      <Box sx={{ px: 1.25, pt: 1 }}>
        <Label right={
          <Tooltip title="Manage channels">
            <IconButton size="small" onClick={onEdit} aria-label="Manage channels" sx={{ p: 0.4 }}><EditIcon sx={{ fontSize: 16 }} /></IconButton>
          </Tooltip>
        }>
          Channels <span style={{ color: text.disabled, letterSpacing: 0 }}>· {rows.length}{live > 0 && <> · <span style={{ color: accent.main }}>{live} live</span></>}</span>
        </Label>
      </Box>
      <Box sx={{ overflowY: 'auto', flex: 1, px: 0.75, pb: 0.75 }}>
        {!loaded ? (
          <PanelSkeleton rows={6} rowHeight={40} />
        ) : rows.length === 0 ? (
          <EmptyState icon={<RadioIcon />} title="No channels configured" hint="Use the edit button above to add frequencies." />
        ) : rows.map(r => (
          <ChannelRow key={r.channel.id ?? r.channel.frequency} r={r} receiver={receiverOf?.(r.channel)} nameFor={nameFor} onHold={onHold} onToggleAvoid={onToggleAvoid}
            monitoring={monitoring != null && Math.abs(monitoring - r.channel.frequency) < 0.0001} onMonitor={onMonitor} />
        ))}
      </Box>
    </Panel>
  );
}

export default memo(OpsChannelList);
