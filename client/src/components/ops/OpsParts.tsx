/** Small building blocks of the Ops dashboard layout. */
import { Box, Tooltip, Typography } from '@mui/material';
import { alpha } from '@mui/material/styles';
import type { ActivityBucket } from '../../lib/activityGrid';
import { accent, status, surface, text, typography } from '../../theme/tokens';
import { modeLabel, type SdrDeviceState, type SystemStats } from './opsData';

const MONO = typography.mono;

/** Uppercase panel heading with an optional right-hand slot. */
export const Label = ({ children, right }: { children: React.ReactNode; right?: React.ReactNode }) => (
  <Box sx={{ display: 'flex', alignItems: 'center', gap: 1, mb: 0.75, minHeight: 24 }}>
    <Typography component="h2" sx={{ fontSize: '0.6875rem', fontWeight: 700, letterSpacing: '0.12em', color: text.secondary, textTransform: 'uppercase' }}>
      {children}
    </Typography>
    <Box flexGrow={1} />
    {right}
  </Box>
);

export const Panel = ({ children, sx }: { children: React.ReactNode; sx?: object }) => (
  <Box sx={{ bgcolor: surface.surface, border: `1px solid ${surface.border}`, borderRadius: '10px', p: 1.25, ...sx }}>
    {children}
  </Box>
);

export const ModeChip = ({ mode }: { mode?: string }) => {
  const m = modeLabel(mode);
  if (!m) return null;
  const isP25 = m === 'P25';
  const isDmr = m === 'DMR';
  const dmrColor = '#A78BFA';
  return (
    <Box component="span" sx={{
      fontFamily: MONO, fontSize: '0.6875rem', fontWeight: 700, px: 0.5, py: '1px', borderRadius: '4px', lineHeight: 1.4, flexShrink: 0,
      color: isP25 ? status.info : isDmr ? dmrColor : text.secondary,
      bgcolor: isP25 ? alpha(status.info, 0.14) : isDmr ? alpha(dmrColor, 0.16) : alpha('#fff', 0.06),
    }}>{m}</Box>
  );
};

export const Led = ({ on, color = accent.main }: { on: boolean; color?: string }) => (
  <Box sx={{
    width: 7, height: 7, borderRadius: '50%', flexShrink: 0,
    bgcolor: on ? color : surface.borderStrong, boxShadow: on ? `0 0 6px ${color}` : 'none',
  }} />
);

/** Thin horizontal signal meter, 0-100. */
export const SignalBar = ({ value, width = 52 }: { value: number; width?: number }) => (
  <Box role="meter" aria-valuenow={Math.round(value)} aria-valuemin={0} aria-valuemax={100} aria-label="Signal"
    sx={{ width, height: 4, borderRadius: 2, bgcolor: alpha('#fff', 0.07), overflow: 'hidden', flexShrink: 0 }}>
    {/* Changes ~10x a second: a `style` width, not `sx`, so emotion does not mint a class per value. */}
    <Box style={{ width: `${Math.min(100, Math.max(0, value)).toFixed(0)}%` }} sx={{ height: '100%', bgcolor: accent.main, transition: 'width 0.15s linear' }} />
  </Box>
);

export const Kpi = ({ label, value, sub }: { label: string; value: string; sub?: string }) => (
  <Box sx={{ bgcolor: surface.raised, borderRadius: '8px', px: 1.25, py: 0.9, minWidth: 0 }}>
    <Typography sx={{ fontSize: '0.6875rem', color: text.secondary, letterSpacing: '0.08em', textTransform: 'uppercase' }} noWrap>{label}</Typography>
    <Typography sx={{ fontFamily: MONO, fontSize: '1.15rem', fontWeight: 700, color: text.primary, lineHeight: 1.3 }} noWrap>{value}</Typography>
    {sub && <Typography sx={{ fontSize: '0.6875rem', color: text.disabled }} noWrap>{sub}</Typography>}
  </Box>
);

/** Hourly bars for the last 24h; the current hour is highlighted. */
export const ActivityBars = ({ buckets, height = 40 }: { buckets: ActivityBucket[]; height?: number }) => {
  const max = Math.max(1, ...buckets.map(b => b.count));
  return (
    <Box>
      <Box sx={{ display: 'flex', alignItems: 'flex-end', gap: '2px', height }}>
        {buckets.map((b, i) => (
          <Tooltip key={b.hour} title={`${new Date(b.hour).toLocaleTimeString([], { hour: 'numeric' })}: ${b.count} calls`}>
            <Box sx={{
              flex: 1, height: `${Math.max(4, (b.count / max) * 100)}%`, borderRadius: '2px',
              bgcolor: i === buckets.length - 1 ? accent.main : alpha(accent.main, 0.35),
            }} />
          </Tooltip>
        ))}
      </Box>
      <Box sx={{ display: 'flex', justifyContent: 'space-between', mt: 0.4 }}>
        {['-24h', '-12h', 'now'].map(l => (
          <Typography key={l} sx={{ fontSize: '0.6875rem', color: text.disabled, fontFamily: MONO }}>{l}</Typography>
        ))}
      </Box>
    </Box>
  );
};

/** Ranked bars: label · bar · value. */
export const RankBars = ({ rows }: { rows: { key: string; label: string; value: number; color?: string }[] }) => {
  const max = Math.max(1, ...rows.map(r => r.value));
  return (
    <Box sx={{ display: 'grid', gridTemplateColumns: 'minmax(0, 110px) 1fr 36px', alignItems: 'center', columnGap: 1, rowGap: 0.6 }}>
      {rows.map(r => (
        <Box key={r.key} sx={{ display: 'contents' }}>
          <Typography sx={{ fontSize: '0.72rem', color: text.secondary }} noWrap>{r.label}</Typography>
          <Box sx={{ height: 6, borderRadius: 3, bgcolor: alpha('#fff', 0.05) }}>
            <Box sx={{ width: `${(r.value / max) * 100}%`, height: '100%', borderRadius: 3, bgcolor: r.color ?? accent.dim }} />
          </Box>
          <Typography sx={{ fontSize: '0.7rem', fontFamily: MONO, color: text.primary, textAlign: 'right' }}>{r.value}</Typography>
        </Box>
      ))}
    </Box>
  );
};

const roleLabel = (d: SdrDeviceState) => (d.role === 'FastScan' ? 'Wideband' : d.role === 'Hop' ? 'Hopping' : d.role === 'Radio' ? 'Own scan' : 'Idle');

/** Each receiver's state, then the host's CPU, memory, temperature and transcription queue. */
export const HealthBlock = ({ devices, sys }: { devices?: SdrDeviceState[]; sys: SystemStats | null }) => (
  <Box sx={{ display: 'flex', flexDirection: 'column', gap: 0.75 }}>
    {(devices ?? []).map(d => (
      <Box key={d.id} sx={{ display: 'flex', alignItems: 'center', gap: 1 }}>
        <Led on={d.isHardwareConnected} color={d.isHardwareConnected ? accent.main : status.error} />
        <Typography sx={{ fontSize: '0.78rem', fontWeight: 600, minWidth: 46 }} noWrap>{d.label || d.serial}</Typography>
        <Typography sx={{ fontSize: '0.6875rem', color: text.secondary, flex: 1, minWidth: 0 }} noWrap>
          {d.isHardwareConnected ? roleLabel(d) : 'Disconnected'} · {d.frequencies.length} ch{d.gainClass && ` · ${d.gainClass}`}{d.gain != null ? ` ${d.gain.toFixed(1)} dB` : ''}
        </Typography>
      </Box>
    ))}
    {sys && (
      <Box sx={{ display: 'flex', flexWrap: 'wrap', columnGap: 1.5, mt: 0.25, fontFamily: MONO, fontSize: '0.6875rem', color: text.secondary }}>
        <span>CPU <b style={{ color: text.primary }}>{Math.round(sys.cpuPercent)}%</b></span>
        <span>MEM <b style={{ color: text.primary }}>{Math.round(sys.memPercent)}%</b></span>
        {sys.tempCelsius != null && <span>TEMP <b style={{ color: text.primary }}>{Math.round(sys.tempCelsius)}°C</b></span>}
        <span title="Transcriptions waiting">QUEUE <b style={{ color: text.primary }}>{sys.transcription.queued}</b></span>
      </Box>
    )}
  </Box>
);
