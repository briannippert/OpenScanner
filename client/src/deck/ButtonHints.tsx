import { memo } from 'react';
import { Box, Typography } from '@mui/material';

export interface Hint {
  /** Glyph shown in the button badge: A, B, X, Y, LB, RB, LT, RT, ☰, ⧉. */
  button: string;
  label: string;
}

const FACE_COLORS: Record<string, string> = {
  // The Deck's face buttons are monochrome; colour-code them lightly for quick reading.
  A: '#39ff88', B: '#ff5d5d', X: '#3bc9ff', Y: '#ffb638',
};

/** Bottom strip naming what each controller button does right now. */
function ButtonHints({ hints }: { hints: Hint[] }) {
  return (
    <Box
      component="footer"
      aria-label="Controller buttons"
      sx={{
        height: 44, flexShrink: 0, display: 'flex', alignItems: 'center', justifyContent: 'flex-end', gap: 2.5, px: 2,
        bgcolor: 'surface.raised', borderTop: '1px solid', borderColor: 'surface.border',
      }}
    >
      {hints.map(h => (
        <Box key={h.button + h.label} sx={{ display: 'flex', alignItems: 'center', gap: 0.75 }}>
          <Box
            sx={{
              minWidth: 28, height: 28, px: h.button.length > 1 ? 0.75 : 0, borderRadius: h.button.length > 1 ? 1 : '50%',
              display: 'grid', placeItems: 'center', fontSize: '0.8rem', fontWeight: 800,
              color: 'background.default', bgcolor: FACE_COLORS[h.button] ?? 'text.secondary',
            }}
          >
            {h.button}
          </Box>
          <Typography variant="body2" color="text.secondary" sx={{ fontWeight: 600 }}>{h.label}</Typography>
        </Box>
      ))}
    </Box>
  );
}

export default memo(ButtonHints);
