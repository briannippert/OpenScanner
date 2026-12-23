import React from 'react';
import { Box, Tooltip } from '@mui/material';
import { accent, text } from '../../theme/tokens';
import { niceMax } from '../../lib/stats';
import { AxisText } from './chartParts';

export interface ColumnSegment {
  key: string;
  value: number;
  color: string;
}

export interface Column {
  key: string;
  /** Height of the column; for a stacked column, the sum of its segments. */
  value: number;
  /** Stacked segments, bottom first. Without them the column is one bar in the accent color. */
  segments?: ColumnSegment[];
  /** The same slot in the previous window, drawn as a dashed tick across the slot. */
  previous?: number;
  /** Tooltip text for the whole slot. */
  tooltip: React.ReactNode;
  /** Axis label under the slot. */
  tick: string;
}

interface Props {
  columns: Column[];
  /** Formats axis and peak figures. */
  format: (value: number) => string;
  /** Short description of the whole chart for screen readers. */
  ariaLabel: string;
  height?: number;
  /** Label every slot (a histogram) rather than about four along the axis (a time series). */
  everyTick?: boolean;
  /** Label the tallest column with its value. */
  labelPeak?: boolean;
  onSelect?: (index: number) => void;
}

/**
 * A column chart drawn with boxes: one y axis from zero, three recessive gridlines,
 * a tooltip for each slot (the whole slot is the hover target, not just the bar),
 * and a 2px surface gap between stacked segments.
 */
const ColumnChart: React.FC<Props> = ({ columns, format, ariaLabel, height = 160, everyTick, labelPeak = true, onSelect }) => {
  const max = Math.max(0, ...columns.map(c => Math.max(c.value, c.previous ?? 0)));
  const top = niceMax(max);
  const peakValue = Math.max(0, ...columns.map(c => c.value));
  const peak = columns.findIndex(c => c.value === peakValue);
  // About four labels along the axis (few enough for a phone), always including the last.
  const every = everyTick ? 1 : Math.max(1, Math.ceil(columns.length / 4));
  const showTick = (i: number) => (columns.length - 1 - i) % every === 0;
  const pct = (v: number) => `${(v / top) * 100}%`;

  return (
    <Box role="img" aria-label={ariaLabel} sx={{ display: 'grid', gridTemplateColumns: 'auto 1fr', columnGap: 1 }}>
      <Box sx={{ height, display: 'flex', flexDirection: 'column', justifyContent: 'space-between', alignItems: 'flex-end' }}>
        {[top, top / 2, 0].map(v => <AxisText key={v}>{format(v)}</AxisText>)}
      </Box>

      <Box sx={{ position: 'relative', height }}>
        {[0, 50, 100].map(p => (
          <Box key={p} sx={{ position: 'absolute', left: 0, right: 0, top: `${p}%`, borderTop: '1px solid', borderColor: 'surface.border' }} />
        ))}
        <Box sx={{ position: 'absolute', inset: 0, display: 'flex', alignItems: 'stretch', gap: columns.length > 60 ? '1px' : '2px' }}>
          {columns.map((c, i) => (
            <Tooltip key={c.key} title={c.tooltip} arrow placement="top">
              <Box
                onClick={onSelect ? () => onSelect(i) : undefined}
                sx={{
                  position: 'relative', flex: 1, minWidth: 0, display: 'flex', flexDirection: 'column', justifyContent: 'flex-end', alignItems: 'center',
                  cursor: onSelect ? 'pointer' : 'default',
                  '&:hover': { bgcolor: 'rgba(255,255,255,0.03)' },
                  '&:hover .bar': { filter: 'brightness(1.2)' },
                }}
              >
                {labelPeak && i === peak && peakValue > 0 && (
                  <Box sx={{ mb: 0.25 }}><AxisText>{format(c.value)}</AxisText></Box>
                )}
                {(() => {
                  const shown = (c.segments ?? [{ key: 'value', value: c.value, color: accent.main }]).filter(s => s.value > 0);
                  // A column too short for its gaps is drawn without them, so it is never taller than its value.
                  const roomy = (c.value / top) * height >= shown.length * 4;
                  return (
                    <Box sx={{ width: '100%', maxWidth: 28, height: pct(c.value), display: 'flex', flexDirection: 'column-reverse', gap: roomy ? '2px' : 0 }}>
                      {shown.map((s, j) => (
                        <Box
                          key={s.key}
                          className="bar"
                          sx={{
                            // Shares of the column; the gaps come out of the column's height.
                            flex: `${s.value} 1 0`,
                            // Keep a non-zero slot visible even when it is tiny next to the peak.
                            minHeight: roomy || shown.length === 1 ? 2 : 0,
                            bgcolor: s.color,
                            borderRadius: j === shown.length - 1 ? '4px 4px 0 0' : 0,
                          }}
                        />
                      ))}
                    </Box>
                  );
                })()}
                {c.previous !== undefined && c.previous > 0 && (
                  <Box aria-hidden sx={{
                    position: 'absolute', left: '8%', right: '8%', bottom: pct(c.previous),
                    borderTop: `2px dashed ${text.secondary}`, pointerEvents: 'none',
                  }} />
                )}
              </Box>
            </Tooltip>
          ))}
        </Box>
      </Box>

      <Box />
      <Box sx={{ display: 'flex', gap: columns.length > 60 ? '1px' : '2px', mt: 0.5 }}>
        {columns.map((c, i) => (
          // A label is wider than its slot, so it overhangs both sides, except the
          // last, which is pinned to the right edge so it never leaves the chart.
          <Box key={c.key} sx={{ flex: 1, minWidth: 0, display: 'flex', justifyContent: !everyTick && i === columns.length - 1 ? 'flex-end' : 'center' }}>
            {showTick(i) && <AxisText>{c.tick}</AxisText>}
          </Box>
        ))}
      </Box>
    </Box>
  );
};

export default ColumnChart;
