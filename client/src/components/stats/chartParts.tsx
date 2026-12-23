import React from 'react';
import { Box, Typography } from '@mui/material';
import { MONO } from './chartFormat';

/** Small tabular figure for axes and bar ends. */
export const AxisText: React.FC<{ children: React.ReactNode; align?: 'left' | 'right' | 'center' }> = ({ children, align }) => (
  <Typography
    variant="caption"
    component="span"
    sx={{ color: 'text.disabled', fontSize: '0.62rem', lineHeight: 1, whiteSpace: 'nowrap', fontFamily: MONO, fontVariantNumeric: 'tabular-nums', textAlign: align }}
  >
    {children}
  </Typography>
);

/** A legend: a swatch and a name per series, in the series' own order. */
export const Legend: React.FC<{ items: { key: string; name: string; color: string; dashed?: boolean }[] }> = ({ items }) => (
  <Box component="ul" sx={{ listStyle: 'none', m: 0, p: 0, display: 'flex', flexWrap: 'wrap', columnGap: 2, rowGap: 0.5 }}>
    {items.map(i => (
      <Box component="li" key={i.key} sx={{ display: 'flex', alignItems: 'center', gap: 0.75, minWidth: 0, maxWidth: 220 }}>
        <Box aria-hidden sx={i.dashed
          ? { width: 14, height: 0, borderTop: `2px dashed ${i.color}`, flexShrink: 0 }
          : { width: 10, height: 10, borderRadius: '3px', bgcolor: i.color, flexShrink: 0 }} />
        <Typography variant="caption" sx={{ color: 'text.secondary' }} noWrap>{i.name}</Typography>
      </Box>
    ))}
  </Box>
);
