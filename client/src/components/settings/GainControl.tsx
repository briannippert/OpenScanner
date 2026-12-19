import { Box, ToggleButton, ToggleButtonGroup, Typography } from '@mui/material';
import NumberField from './NumberField';
import { MANUAL_GAIN } from '../../lib/radios';

interface Props {
    label: string;
    /** dB; 0 is automatic, as the server and rtl_sdr have it. */
    value: number;
    max?: number;
    onCommit: (gain: number) => void;
    hideLabel?: boolean;
}

/** One tuner gain: Automatic, or Manual with a number. */
export default function GainControl({ label, value, max = 60, onCommit, hideLabel }: Props) {
    return (
        <Box role="group" aria-label={label} sx={{ display: 'flex', alignItems: 'center', gap: 1, flexWrap: 'wrap' }}>
            {!hideLabel && <Typography variant="body2" fontWeight={600}>{label}</Typography>}
            <ToggleButtonGroup size="small" exclusive value={value === 0 ? 'auto' : 'manual'}
                onChange={(_, v: 'auto' | 'manual' | null) => { if (v) onCommit(v === 'auto' ? 0 : MANUAL_GAIN); }}>
                <ToggleButton value="auto" aria-label={`${label}: Automatic`}>Automatic</ToggleButton>
                <ToggleButton value="manual" aria-label={`${label}: Manual`}>Manual</ToggleButton>
            </ToggleButtonGroup>
            {value !== 0 && (
                <NumberField key={value} label="dB" ariaLabel={`${label} in dB`} value={value} min={0.1} max={max} onCommit={onCommit} />
            )}
        </Box>
    );
}
