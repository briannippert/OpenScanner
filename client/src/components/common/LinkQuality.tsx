import { Tooltip, Typography } from '@mui/material';
import type { ParallelChannelState } from '../../types';
import { status, text, typography } from '../../theme/tokens';

export default function LinkQuality({ quality }: { quality: ParallelChannelState['quality'] }) {
  if (!quality?.checks && !quality?.ldu2Checks) return null;
  const { checks, errors, ldu2Checks = 0, ldu2Errors = 0 } = quality;
  const warning = errors / checks >= 0.1 || ldu2Errors / ldu2Checks >= 0.1;
  const detail = ldu2Checks ? ` · LDU2 sync: ${ldu2Errors} failed out of ${ldu2Checks}` : '';
  return (
    <Tooltip title={`P25 link control · ${errors} failed out of ${checks} checks${detail} · Up to 100 results per check. A failed LC check means call details such as the radio ID could not be recovered. Voice may still be audible.`}>
      <Typography component="span" sx={{ flexShrink: 0, whiteSpace: 'nowrap', fontFamily: typography.mono,
        fontSize: '0.6875rem', color: warning ? status.warn : text.secondary }}>
        {checks ? `LC ${checks - errors}/${checks}` : `LDU2 ${ldu2Checks - ldu2Errors}/${ldu2Checks}`}
      </Typography>
    </Tooltip>
  );
}
