import React from 'react';
import { accent } from '../../theme/tokens';

/** A tiny trend line with no axes: the shape of a series, beside its total. */
const Sparkline: React.FC<{ values: number[]; width?: number; height?: number; color?: string }> = ({
  values, width = 64, height = 18, color = accent.main,
}) => {
  if (values.length < 2) return null;
  const max = Math.max(1, ...values);
  const step = width / (values.length - 1);
  // Inset by the stroke so the peak and the baseline are not clipped.
  const y = (v: number) => 1 + (height - 2) * (1 - v / max);
  const points = values.map((v, i) => `${(i * step).toFixed(1)},${y(v).toFixed(1)}`).join(' ');
  return (
    <svg width={width} height={height} viewBox={`0 0 ${width} ${height}`} aria-hidden style={{ display: 'block', flexShrink: 0 }}>
      <polyline points={points} fill="none" stroke={color} strokeWidth={1.5} strokeLinejoin="round" strokeLinecap="round" />
    </svg>
  );
};

export default Sparkline;
