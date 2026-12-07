/**
 * Ops layout: what the scanner is doing right now, compact. `strip` is one wide band for the
 * center column; `card` stacks the same content for a narrow screen.
 */
import { Box, Button, Typography } from '@mui/material';
import { alpha } from '@mui/material/styles';
import SkipNext from '@mui/icons-material/SkipNext';
import PanTool from '@mui/icons-material/PanTool';
import type { Channel, ScannerState } from '../../types';
import { chainLabel, srcLabel, tgLabel, type NameFor } from '../../lib/aliasLabels';
import { accent, status, surface, text, typography } from '../../theme/tokens';
import { dbToPercent } from './opsData';
import { Led, ModeChip } from './OpsParts';

interface Props {
  state: ScannerState;
  manualHold?: number;
  channelCount: number;
  nameFor?: NameFor;
  /** Skip what is on the air; given the displayed channel's frequency when there is one. */
  onSkip: (frequency?: number) => void;
  /** Hold the displayed channel, or resume scanning while something is held. */
  onHold: (channel?: Channel) => void;
  variant: 'strip' | 'card';
}

const MONO = typography.mono;

const Badge = ({ label, color, solid }: { label: string; color: string; solid?: boolean }) => (
  <Box component="span" sx={{
    fontFamily: MONO, fontSize: '0.6rem', fontWeight: 700, px: 0.6, borderRadius: '4px', letterSpacing: '0.06em', whiteSpace: 'nowrap',
    color: solid ? '#fff' : color, bgcolor: solid ? color : 'transparent', border: `1px solid ${alpha(color, 0.7)}`,
    animation: solid ? 'pulse 0.6s infinite alternate' : 'none',
  }}>{label}</Box>
);

export default function NowReceiving({ state, manualHold, channelCount, nameFor, onSkip, onHold, variant }: Props) {
  const active = state.parallelChannels?.filter(p => p.isActive) ?? [];
  const primary = active[0];
  const receiving = state.status === 'RECEIVING' || state.status === 'MONITORING' || active.length > 0;
  const ch = primary?.channel ?? (receiving || manualHold ? state.currentChannel : undefined);
  const signal = primary ? dbToPercent(primary.signalStrength) : receiving ? state.signalStrength : 0;
  const src = primary ? primary.sourceID : state.sourceID;
  const tg = primary ? primary.targetID : state.targetID;
  const chain = primary ? primary.speakerChain : state.speakerChain;
  const tone = primary ? primary.currentTone : state.currentTone;
  const emergency = tone === 'EMRG' || active.some(p => p.currentTone === 'EMRG');
  const others = active.slice(1);
  // Encrypted calls aren't active, so on a parallel scan name the channel as well.
  const encryptedParallel = state.parallelChannels?.find(p => p.encryptedCall);
  const encrypted = encryptedParallel
    ? `${encryptedParallel.channel.alphaTag || encryptedParallel.channel.frequency.toFixed(4)}: ${encryptedParallel.encryptedCall}`
    : state.encryptedCall;
  const card = variant === 'card';
  const held = manualHold != null;
  const statusLabel = held ? 'HOLD' : receiving ? 'RECEIVING' : state.status;
  const statusColor = emergency ? status.error : held ? status.warn : receiving ? accent.main : text.secondary;

  const at = ch?.alphaTag ?? '';
  const fq = ch?.frequency ?? state.currentFrequency ?? 0;
  const who = (src != null || tg != null || chain) && (
    <span>
      <span style={{ color: text.disabled }}>SRC </span>
      <b style={{ color: status.warn }}>{chain ? chainLabel(nameFor, chain, at, fq) : srcLabel(nameFor, src, at, fq)}</b>
      <span style={{ color: text.disabled }}> → TG </span>
      <b style={{ color: status.info }}>{tgLabel(nameFor, tg, at, fq)}</b>
    </span>
  );

  const meta = (
    <Box sx={{ display: 'flex', alignItems: 'center', columnGap: 1, flexWrap: 'wrap', fontFamily: MONO, fontSize: '0.72rem', color: text.secondary, minWidth: 0 }}>
      {ch ? <>
        <span style={{ color: accent.main }}>{ch.frequency.toFixed(4)}</span>
        <ModeChip mode={ch.mode} />
        {receiving && who}
        {receiving && !primary && state.currentSignalDb != null && <span>{state.currentSignalDb.toFixed(1)} dB</span>}
      </> : <span>Watching {channelCount} channel{channelCount === 1 ? '' : 's'}</span>}
    </Box>
  );

  const ring = (
    <Box aria-hidden style={{ background: `conic-gradient(${statusColor} ${(signal * 3.6).toFixed(0)}deg, ${alpha('#fff', 0.08)} 0)` }}
      sx={{ width: 46, height: 46, borderRadius: '50%', flexShrink: 0, display: 'grid', placeItems: 'center' }}>
      <Box sx={{ width: 38, height: 38, borderRadius: '50%', bgcolor: surface.surface, display: 'grid', placeItems: 'center' }}>
        <Typography sx={{ fontFamily: MONO, fontSize: '0.7rem', fontWeight: 700, color: receiving ? statusColor : text.disabled }}>
          {receiving ? `${Math.round(signal)}%` : '—'}
        </Typography>
      </Box>
    </Box>
  );

  const btn = { fontSize: '0.68rem', py: 0.2, px: 1, minWidth: 0, borderColor: surface.borderStrong, whiteSpace: 'nowrap' } as const;
  const buttons = (
    <Box sx={{ display: 'flex', gap: 0.75, flexShrink: 0 }}>
      <Button size="small" variant={held ? 'contained' : 'outlined'} color={held ? 'warning' : 'inherit'} onClick={() => onHold(ch)} disabled={!held && !ch}
        startIcon={<PanTool sx={{ fontSize: '14px !important' }} />} sx={btn}>
        {held ? 'Resume' : 'Hold'}
      </Button>
      <Button size="small" variant="outlined" color="inherit" onClick={() => onSkip(ch?.frequency)} disabled={!receiving}
        startIcon={<SkipNext sx={{ fontSize: '16px !important' }} />} sx={btn}>
        Skip
      </Button>
    </Box>
  );

  return (
    <Box data-testid="now-receiving" sx={{
      bgcolor: surface.surface, borderRadius: '10px', p: 1.25,
      border: `1px solid ${receiving || held ? alpha(statusColor, 0.55) : surface.border}`,
      boxShadow: receiving ? `0 0 18px ${alpha(statusColor, 0.08)}` : 'none',
      display: 'flex', flexDirection: card ? 'column' : 'row', gap: card ? 1 : 2, alignItems: card ? 'stretch' : 'center',
      transition: 'border-color 0.3s ease, box-shadow 0.3s ease',
    }}>
      <Box sx={{ display: 'flex', alignItems: 'center', gap: 1.25, minWidth: 0, flex: card ? undefined : '0 1 auto' }}>
        {ring}
        <Box sx={{ minWidth: 0 }}>
          <Box sx={{ display: 'flex', alignItems: 'center', gap: 0.75, flexWrap: 'wrap' }}>
            <Led on={receiving || held} color={statusColor} />
            <Typography sx={{ fontSize: '0.62rem', fontWeight: 700, letterSpacing: '0.14em', color: statusColor }}>{statusLabel}</Typography>
            {emergency && <Badge label="! EMERGENCY" color={status.error} solid />}
            {encrypted && <Badge label={`ENCRYPTED · ${encrypted}`} color={status.warn} />}
            {tone && tone !== 'EMRG' && tone !== 'ANALOG' && <Badge label={tone} color={status.info} />}
            {state.lastDetectedTone && <Badge label={`ALERT · ${state.lastDetectedTone}`} color={status.warn} />}
          </Box>
          <Typography sx={{ fontFamily: MONO, fontWeight: 700, fontSize: '1.3rem', color: receiving ? text.primary : text.secondary, lineHeight: 1.2 }} noWrap>
            {ch?.alphaTag || (ch ? `${ch.frequency.toFixed(4)} MHz` : state.status === 'IDLE' ? 'Idle' : 'Scanning…')}
          </Typography>
          {!card && meta}
        </Box>
      </Box>
      {card && meta}

      {receiving && state.lastTranscription ? (
        <Typography title={state.lastTranscription} sx={{
          flex: card ? undefined : 1, minWidth: card ? 0 : 200, fontStyle: 'italic', fontSize: '0.85rem', color: alpha(accent.bright, 0.9),
          borderLeft: card ? 'none' : `1px solid ${surface.border}`, pl: card ? 0 : 2,
          display: '-webkit-box', WebkitLineClamp: 2, WebkitBoxOrient: 'vertical', overflow: 'hidden',
        }}>
          “{state.lastTranscription}”
        </Typography>
      ) : !card && <Box flex={1} />}

      <Box sx={{ display: 'flex', alignItems: 'center', gap: 1, flexShrink: 0, justifyContent: 'space-between' }}>
        {others.length > 0 && (
          <Typography sx={{ fontSize: '0.68rem', color: text.secondary, display: card ? 'block' : { xs: 'none', xl: 'block' } }} noWrap>
            Also live: <b style={{ color: accent.main }}>{others.map(o => o.channel.alphaTag || o.channel.frequency).join(', ')}</b>
          </Typography>
        )}
        {buttons}
      </Box>
    </Box>
  );
}
