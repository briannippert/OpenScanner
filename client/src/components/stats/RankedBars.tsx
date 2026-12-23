import React from 'react';
import { Box, ButtonBase, Tooltip, Typography } from '@mui/material';
import { accent, surface } from '../../theme/tokens';
import { MONO, plural } from './chartFormat';
import Sparkline from './Sparkline';

export interface RankedRow {
  key: string;
  name: string;
  /** Smaller text beside the name (e.g. the channel a talkgroup was heard on). */
  sub?: string;
  count: number;
  /** Extra figure shown after the count (e.g. airtime). */
  detail?: string;
  /** A line under the bar (e.g. when the channel was last heard). */
  note?: string;
  /** The row's activity over the window, as a sparkline. */
  trend?: number[];
  /** Swatch color, when the row is a series in a chart nearby. */
  color?: string;
}

interface Props {
  rows: RankedRow[];
  empty: string;
  /** What a count is: "transmission", "incident". */
  unit?: string;
  /** Makes each row a button, e.g. to open its calls. */
  onSelect?: (row: RankedRow) => void;
  /** The action a row's button performs, for its accessible name: "Show calls". */
  selectLabel?: string;
}

/** A ranked list as horizontal bars, longest first, each scaled to the top row. */
const RankedBars: React.FC<Props> = ({ rows, empty, unit = 'transmission', onSelect, selectLabel = 'Show calls' }) => {
  if (rows.length === 0) return <Typography variant="caption" color="text.secondary">{empty}</Typography>;
  const max = Math.max(...rows.map(r => r.count));
  return (
    <Box component="ol" sx={{ listStyle: 'none', m: 0, p: 0, display: 'flex', flexDirection: 'column', gap: 0.5 }}>
      {rows.map(r => {
        const summary = `${r.name}${r.sub ? ` · ${r.sub}` : ''}: ${plural(r.count, unit)}${r.detail ? `, ${r.detail}` : ''}`;
        const body = (
          <Box sx={{ width: '100%', minWidth: 0, textAlign: 'left', py: 0.5, px: 0.75, borderRadius: 1, '&:hover .bar': { bgcolor: accent.bright } }}>
            <Box sx={{ display: 'flex', alignItems: 'center', gap: 1, mb: 0.5 }}>
              {r.color && <Box aria-hidden sx={{ width: 10, height: 10, borderRadius: '3px', bgcolor: r.color, flexShrink: 0 }} />}
              <Typography variant="body2" sx={{ color: 'text.primary', minWidth: 0, flexShrink: 1 }} noWrap>{r.name}</Typography>
              {/* Gives up its width long before the name does. */}
              {r.sub && <Typography variant="caption" sx={{ color: 'text.disabled', minWidth: 0, flexShrink: 1000 }} noWrap>{r.sub}</Typography>}
              <Box sx={{ flexGrow: 1 }} />
              {/* On a phone the name needs the room more than the trend does. */}
              {r.trend && <Box sx={{ display: { xs: 'none', sm: 'block' } }}><Sparkline values={r.trend} /></Box>}
              <Typography variant="caption" sx={{ color: 'text.secondary', whiteSpace: 'nowrap', fontFamily: MONO, fontVariantNumeric: 'tabular-nums' }}>
                {r.count.toLocaleString('en-US')}{r.detail ? ` · ${r.detail}` : ''}
              </Typography>
            </Box>
            <Box sx={{ height: 8, bgcolor: surface.raised, borderRadius: '0 4px 4px 0' }}>
              <Box className="bar" sx={{ height: '100%', width: `${(r.count / max) * 100}%`, minWidth: 2, bgcolor: accent.main, borderRadius: '0 4px 4px 0' }} />
            </Box>
            {r.note && <Typography variant="caption" sx={{ color: 'text.disabled', display: 'block', mt: 0.25 }} noWrap>{r.note}</Typography>}
          </Box>
        );
        return (
          <Tooltip key={r.key} title={onSelect ? `${summary}. Click to ${selectLabel.toLowerCase()}.` : summary} arrow placement="top-start">
            <Box component="li" sx={{ minWidth: 0 }}>
              {onSelect ? (
                <ButtonBase
                  onClick={() => onSelect(r)}
                  aria-label={`${selectLabel}: ${summary}`}
                  sx={{ display: 'block', width: '100%', borderRadius: 1, '&:hover, &.Mui-focusVisible': { bgcolor: 'surface.raised' } }}
                >
                  {body}
                </ButtonBase>
              ) : body}
            </Box>
          </Tooltip>
        );
      })}
    </Box>
  );
};

export default RankedBars;
