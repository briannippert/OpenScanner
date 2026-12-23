import React from 'react';
import { Box, Tooltip, Typography } from '@mui/material';
import ArrowDropUpIcon from '@mui/icons-material/ArrowDropUp';
import ArrowDropDownIcon from '@mui/icons-material/ArrowDropDown';

interface Props {
  label: string;
  value: string;
  detail?: string;
  /** Percentage change against the previous window; null when there is nothing to compare. */
  change?: number | null;
  /** How the previous window is described in the change's tooltip, e.g. "the 7 days before". */
  previousLabel?: string;
  /** The previous window's figure, formatted, for the tooltip. */
  previousValue?: string;
}

/**
 * One headline figure. The change against the previous window is shown in text inks
 * with an arrow, not red or green: more traffic is neither good nor bad.
 */
const StatTile: React.FC<Props> = ({ label, value, detail, change, previousLabel, previousValue }) => (
  <Box sx={{ p: 2, bgcolor: 'surface.surface', border: '1px solid', borderColor: 'surface.border', borderRadius: 2, minWidth: 0 }}>
    <Typography variant="caption" sx={{ color: 'text.secondary', display: 'block' }} noWrap>{label}</Typography>
    <Box sx={{ display: 'flex', alignItems: 'baseline', gap: 0.75, minWidth: 0 }}>
      <Typography sx={{ fontSize: { xs: '1.25rem', sm: '1.6rem' }, fontWeight: 600, lineHeight: 1.25, color: 'text.primary' }} noWrap>{value}</Typography>
      {change != null && (
        <Tooltip title={`${previousValue ?? ''} in ${previousLabel ?? 'the previous period'}`} arrow>
          <Typography
            variant="caption"
            aria-label={`${change === 0 ? 'No change' : `${change > 0 ? 'Up' : 'Down'} ${Math.abs(change)}%`} from ${previousLabel ?? 'the previous period'}`}
            sx={{ display: 'inline-flex', alignItems: 'center', color: 'text.secondary', whiteSpace: 'nowrap', fontVariantNumeric: 'tabular-nums' }}
          >
            {change > 0 ? <ArrowDropUpIcon sx={{ fontSize: 18, mx: -0.5 }} /> : change < 0 ? <ArrowDropDownIcon sx={{ fontSize: 18, mx: -0.5 }} /> : null}
            {change === 0 ? '±0%' : `${Math.abs(change)}%`}
          </Typography>
        </Tooltip>
      )}
    </Box>
    <Typography variant="caption" sx={{ color: 'text.disabled', display: 'block', minHeight: '1.4em' }} noWrap>{detail ?? ''}</Typography>
  </Box>
);

export default StatTile;
