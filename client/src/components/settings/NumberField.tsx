import { useState } from 'react';
import { TextField } from '@mui/material';

interface Props {
    label: string;
    /** Read out instead of the label, when the label alone is ambiguous. */
    ariaLabel?: string;
    value: number;
    min: number;
    max: number;
    step?: number;
    onCommit: (v: number) => void;
}

/**
 * A number input that saves on blur or Enter, not on every keystroke (each save restarts the
 * SDR). Seeded from the saved value: key it by that value, so a save (or a change from
 * elsewhere) remounts it with the new one.
 */
export default function NumberField({ label, ariaLabel = label, value, min, max, step = 0.1, onCommit }: Props) {
    const [draft, setDraft] = useState(String(value));
    const commit = () => {
        const v = parseFloat(draft);
        if (!Number.isFinite(v) || v < min || v > max) { setDraft(String(value)); return; }
        if (v !== value) onCommit(v);
    };
    return (
        <TextField
            label={label}
            type="number"
            size="small"
            value={draft}
            inputProps={{ min, max, step, 'aria-label': ariaLabel }}
            onChange={e => setDraft(e.target.value)}
            onBlur={commit}
            onKeyDown={e => { if (e.key === 'Enter') (e.target as HTMLInputElement).blur(); }}
            sx={{ width: 96 }}
        />
    );
}
