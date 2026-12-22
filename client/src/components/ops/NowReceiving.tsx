import { MutedLabel } from '../channels/LiveMute';
/**
 * Ops layout: what the scanner is doing right now, compact. `strip` is one wide band for the
 * center column; `card` stacks the same content for a narrow screen.
 */
import { useEffect, useRef } from 'react';
import { Box, Button, ButtonBase, Typography } from '@mui/material';
import { alpha } from '@mui/material/styles';
import SkipNext from '@mui/icons-material/SkipNext';
import PanTool from '@mui/icons-material/PanTool';
import type { Channel, ScannerState } from '../../types';
import { chainLabel, srcLabel, tgLabel, type NameFor } from '../../lib/aliasLabels';
import { accent, status, surface, text, TOUCH, typography } from '../../theme/tokens';
import { signalLevel } from '../../lib/signalLevel';
import { Led, ModeChip } from './OpsParts';

interface Props {
  state: ScannerState;
  analyser?: AnalyserNode;
  manualHold?: number;
  channelCount: number;
  nameFor?: NameFor;
  /** Skip what is on the air; given the displayed channel's frequency when there is one. */
  onSkip: (frequency?: number) => void;
  /** Hold the displayed channel, or resume scanning while something is held. */
  onHold: (channel?: Channel) => void;
  /** Focus/hold one of the secondary parallel-live channels. */
  onFocusChannel?: (channel: Channel) => void;
  variant: 'strip' | 'card';
}

const MONO = typography.mono;

const Badge = ({ label, color, solid }: { label: string; color: string; solid?: boolean }) => (
  <Box component="span" sx={{
    fontFamily: MONO, fontSize: '0.6875rem', fontWeight: 700, px: 0.6, borderRadius: '4px', letterSpacing: '0.06em', whiteSpace: 'nowrap',
    color: solid ? '#fff' : color, bgcolor: solid ? color : 'transparent', border: `1px solid ${alpha(color, 0.7)}`,
    animation: solid ? 'pulse 0.6s infinite alternate' : 'none',
  }}>{label}</Box>
);

/** Too narrow for the name and the transcript side by side: the transcript takes a line of its own. */
const TIGHT = '@container (max-width: 860px)';

const BAR_COUNT = 12;

/** Lightweight real-time 12-band audio level bars driven by the Web Audio AnalyserNode. */
const MiniAudioBars = ({ analyser, active, color }: { analyser?: AnalyserNode; active: boolean; color: string }) => {
  const canvasRef = useRef<HTMLCanvasElement>(null);

  useEffect(() => {
    const canvas = canvasRef.current;
    if (!canvas) return;
    const ctx = canvas.getContext('2d');
    if (!ctx) return;

    const w = canvas.width;
    const h = canvas.height;
    const barW = 3;
    const gap = (w - BAR_COUNT * barW) / (BAR_COUNT - 1);

    const drawStatic = (levels: number[]) => {
      ctx.clearRect(0, 0, w, h);
      for (let i = 0; i < BAR_COUNT; i++) {
        const bh = Math.max(3, levels[i] * h);
        const x = i * (barW + gap);
        ctx.fillStyle = active ? color : surface.borderStrong;
        ctx.globalAlpha = active ? 0.85 : 0.45;
        ctx.fillRect(x, h - bh, barW, bh);
      }
      ctx.globalAlpha = 1;
    };

    if (!analyser || !active) {
      drawStatic(active ? [0.35, 0.65, 0.9, 0.7, 0.5, 0.85, 0.45, 0.6, 0.35, 0.7, 0.45, 0.25] : Array(BAR_COUNT).fill(0.12));
      return;
    }

    let raf = 0;
    const data = new Uint8Array(analyser.frequencyBinCount);
    const step = Math.max(1, Math.floor((data.length / 2) / BAR_COUNT));

    const tick = () => {
      analyser.getByteFrequencyData(data);
      const levels: number[] = [];
      let energy = 0;
      for (let i = 0; i < BAR_COUNT; i++) {
        const v = data[i * step] / 255;
        energy += v;
        levels.push(v);
      }
      // Show subtle baseline activity if receiving before audio unlocks.
      drawStatic(energy > 0.02 ? levels : [0.3, 0.55, 0.8, 0.65, 0.45, 0.75, 0.4, 0.55, 0.35, 0.6, 0.4, 0.25]);
      raf = requestAnimationFrame(tick);
    };
    tick();
    return () => cancelAnimationFrame(raf);
  }, [analyser, active, color]);

  return (
    <Box aria-hidden sx={{ display: 'flex', alignItems: 'center', pl: 1.5, borderLeft: `1px solid ${surface.border}`, flexShrink: 0 }}>
      <canvas ref={canvasRef} width={58} height={28} style={{ display: 'block' }} />
    </Box>
  );
};

export default function NowReceiving({ state, analyser, manualHold, channelCount, nameFor, onSkip, onHold, onFocusChannel, variant }: Props) {
  const active = state.parallelChannels?.filter(p => p.isActive) ?? [];
  const primary = active[0];
  const receiving = state.status === 'RECEIVING' || state.status === 'MONITORING' || active.length > 0;
  const ch = primary?.channel ?? (receiving || manualHold ? state.currentChannel : undefined);
  const signal = signalLevel(state);
  const src = primary ? primary.sourceID : state.sourceID;
  const tg = primary ? primary.targetID : state.targetID;
  const chain = primary ? primary.speakerChain : state.speakerChain;
  const tone = primary ? primary.currentTone : state.currentTone;
  const emergency = tone === 'EMRG' || active.some(p => p.currentTone === 'EMRG');
  const others = active.slice(1);
  // A trunked system is one channel, with any number of calls.
  const calls = primary?.trunk?.calls.filter(c => c.isActive) ?? [];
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
        <span style={{ color: accent.main, fontWeight: 600 }}>{(calls[0]?.frequency ?? ch.frequency).toFixed(4)}</span>
        <ModeChip mode={ch.mode} />
        {receiving && who}
        {calls.length > 1 && <span>
          <span style={{ color: text.disabled }}>ALSO TG </span>
          <b style={{ color: status.info }}>{calls.slice(1).map(c => tgLabel(nameFor, c.talkgroupId, at, fq)).join(', ')}</b>
        </span>}
      </> : <span>Watching {channelCount} channel{channelCount === 1 ? '' : 's'}</span>}
    </Box>
  );

  const level = (
    <Box sx={{ flexShrink: 0, minWidth: 68, textAlign: 'center', borderRight: `1px solid ${surface.border}`, pr: 1.5 }}>
      <Typography sx={{ fontSize: '0.6875rem', fontWeight: 700, letterSpacing: '0.12em', color: text.secondary }}>
        SIGNAL
      </Typography>
      <Typography sx={{ fontFamily: MONO, fontSize: '0.76rem', fontWeight: 700, whiteSpace: 'nowrap',
        color: receiving ? statusColor : text.disabled }}>
        {signal}
      </Typography>
    </Box>
  );

  const btn = { fontSize: '0.7rem', py: 0.3, px: 1.15, minWidth: 0, borderColor: surface.borderStrong, bgcolor: surface.raised, whiteSpace: 'nowrap' } as const;
  const buttons = (
    <Box sx={{ display: 'flex', gap: 0.75, flexShrink: 0 }}>
      <Button size="small" variant={held ? 'contained' : 'outlined'} color={held ? 'warning' : 'inherit'} onClick={() => onHold(ch)} disabled={!held && !ch}
        startIcon={<PanTool sx={{ fontSize: '14px !important' }} />} sx={held ? { ...btn, bgcolor: undefined } : btn}>
        {held ? 'Resume' : 'Hold'}
      </Button>
      <Button size="small" variant="outlined" color="inherit" onClick={() => onSkip(ch?.frequency)} disabled={!receiving}
        startIcon={<SkipNext sx={{ fontSize: '16px !important' }} />} sx={btn}>
        Skip
      </Button>
    </Box>
  );

  return (
    <Box sx={{ containerType: 'inline-size', flexShrink: 0 }}>
    <Box data-testid="now-receiving" sx={{
      background: receiving || held
        ? `linear-gradient(135deg, #121A24 0%, #101720 60%, ${alpha(statusColor, 0.08)} 100%)`
        : surface.surface,
      borderRadius: '11px', p: 1.35,
      border: `1px solid ${receiving || held ? alpha(statusColor, 0.5) : surface.border}`,
      boxShadow: receiving ? `0 0 24px ${alpha(statusColor, 0.09)}` : 'none',
      display: 'flex', flexDirection: card ? 'column' : 'row', gap: card ? 1 : 1.75, alignItems: card ? 'stretch' : 'center',
      ...(card ? {} : { [TIGHT]: { flexWrap: 'wrap', rowGap: 1 } }),
      transition: 'border-color 0.3s ease, box-shadow 0.3s ease',
    }}>
      <Box sx={{ display: 'flex', alignItems: 'center', gap: 1.5, minWidth: 0, ...(card ? {} : { flex: '0 1 auto', [TIGHT]: { flex: '1 1 0' } }) }}>
        {level}
        <Box sx={{ minWidth: 0 }}>
          <Box sx={{ display: 'flex', alignItems: 'center', gap: 0.75, flexWrap: 'wrap' }}>
            <Led on={receiving || held} color={statusColor} />
            <Typography sx={{ fontSize: '0.6875rem', fontWeight: 700, letterSpacing: '0.14em', color: statusColor }}>{statusLabel}</Typography>
            {emergency && <Badge label="! EMERGENCY" color={status.error} solid />}
            {encrypted && <Badge label={`ENCRYPTED · ${encrypted}`} color={status.warn} />}
            {tone && tone !== 'EMRG' && tone !== 'ANALOG' && <Badge label={tone} color={status.info} />}
            {state.lastDetectedTone && <Badge label={`ALERT · ${state.lastDetectedTone}`} color={status.warn} />}
          </Box>
          <Typography data-channel-name sx={{ fontFamily: MONO, fontWeight: 700, fontSize: '1.25rem', color: receiving ? '#fff' : text.secondary, lineHeight: 1.25 }} noWrap>
            {ch?.alphaTag || (ch ? `${ch.frequency.toFixed(4)} MHz` : state.status === 'IDLE' ? 'Idle' : 'Scanning…')}<MutedLabel channel={ch} />
          </Typography>
          {!card && meta}
        </Box>
      </Box>
      {card && meta}

      {!card && receiving && <MiniAudioBars analyser={analyser} active={receiving} color={statusColor} />}

      {receiving && state.lastTranscription ? (
        <Typography title={state.lastTranscription} sx={{
          flex: card ? undefined : 1, minWidth: card ? 0 : 180, fontStyle: 'italic', fontSize: '0.84rem', color: '#D1FAE5',
          borderLeft: card ? 'none' : `1px solid ${surface.border}`, pl: card ? 0 : 1.75,
          display: '-webkit-box', WebkitLineClamp: 2, WebkitBoxOrient: 'vertical', overflow: 'hidden',
          ...(card ? {} : { [TIGHT]: { order: 1, flexBasis: '100%', borderLeft: 'none', pl: 0 } }),
        }}>
          “{state.lastTranscription}”
        </Typography>
      ) : !card && <Box sx={{ flex: 1, [TIGHT]: { display: 'none' } }} />}

      <Box sx={{ display: 'flex', flexDirection: card ? 'row' : 'column', alignItems: card ? 'center' : 'flex-end', gap: 0.75, flexShrink: 0, justifyContent: 'space-between' }}>
        {others.length > 0 && (
          <Box sx={{ display: 'flex', alignItems: 'center', gap: 0.5, flexWrap: 'wrap', displayPrint: 'none' }}>
            {others.slice(0, 2).map(o => (
              <ButtonBase
                key={o.channel.frequency}
                onClick={() => (onFocusChannel ? onFocusChannel(o.channel) : onHold(o.channel))}
                sx={{
                  fontSize: '0.6875rem',
                  color: text.secondary,
                  bgcolor: alpha(accent.main, 0.08),
                  border: `1px solid ${alpha(accent.main, 0.28)}`,
                  px: 1,
                  py: 0.2,
                  minHeight: 24,
                  [TOUCH]: { minHeight: 36 },
                  borderRadius: '99px',
                  whiteSpace: 'nowrap',
                  '&:hover': { bgcolor: alpha(accent.main, 0.16), color: text.primary },
                }}
              >
                Also live: <Box component="b" sx={{ color: accent.main, ml: 0.5 }}>{o.channel.alphaTag || o.channel.frequency.toFixed(4)}</Box>
              </ButtonBase>
            ))}
          </Box>
        )}
        {buttons}
      </Box>
    </Box>
    </Box>
  );
}
