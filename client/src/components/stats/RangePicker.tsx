import React from 'react';
import { Box, TextField, Typography } from '@mui/material';
import SegmentedControl from '../common/SegmentedControl';
import { PRESETS, type RangeKey } from '../../lib/statsRange';

interface Props {
  value: RangeKey;
  onChange: (value: RangeKey) => void;
  start: string;
  end: string;
  onStartChange: (value: string) => void;
  onEndChange: (value: string) => void;
  error?: string;
}

/** The time range for the whole page: presets measured back from now, or whole days. */
const RangePicker: React.FC<Props> = ({ value, onChange, start, end, onStartChange, onEndChange, error }) => (
  <Box sx={{ display: 'flex', alignItems: 'center', gap: 1.5, flexWrap: 'wrap' }}>
    <SegmentedControl<RangeKey>
      aria-label="Time range"
      size="small"
      segments={[...PRESETS.map(({ value, label }) => ({ value, label })), { value: 'custom', label: 'Custom' }]}
      value={value}
      onChange={onChange}
    />
    {value === 'custom' && (
      <Box sx={{ display: 'flex', alignItems: 'center', gap: 1 }}>
        <TextField
          type="date" size="small" label="From" value={start} onChange={e => onStartChange(e.target.value)}
          slotProps={{ inputLabel: { shrink: true }, htmlInput: { max: end || undefined } }}
          error={!!error}
        />
        <Typography variant="caption" color="text.secondary">to</Typography>
        <TextField
          type="date" size="small" label="To" value={end} onChange={e => onEndChange(e.target.value)}
          slotProps={{ inputLabel: { shrink: true }, htmlInput: { min: start || undefined } }}
          error={!!error}
        />
      </Box>
    )}
    <Typography variant="caption" color={error ? 'error' : 'text.secondary'} role={error ? 'alert' : undefined}>
      {error ?? 'Times are shown in your local time zone.'}
    </Typography>
  </Box>
);

export default RangePicker;
