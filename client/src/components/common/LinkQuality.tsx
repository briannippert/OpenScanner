import { Tooltip, Typography } from '@mui/material';
import type { ParallelChannelState } from '../../types';
import { status, text, typography } from '../../theme/tokens';

export default function LinkQuality({ quality }: { quality: ParallelChannelState['quality'] }) {
  if (!quality?.checks) return null;
  const { checks, errors } = quality;
  return (
    <Tooltip title={`P25 link control · ${errors} failed out of ${checks} checks · last 100 results at most`}>
      <Typography component="span" sx={{ flexShrink: 0, whiteSpace: 'nowrap', fontFamily: typography.mono,
        fontSize: '0.65rem', color: errors / checks >= 0.1 ? status.warn : text.secondary }}>
        LC {checks - errors}/{checks}
      </Typography>
    </Tooltip>
  );
}
