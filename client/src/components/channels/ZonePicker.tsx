import { memo } from 'react';
import { MenuItem, TextField } from '@mui/material';
import type { ReceiverInfo } from '../../types';

interface Props {
  receiver: ReceiverInfo;
  busy: boolean;
  onChange: (zone: number) => void;
  /** Deck: a full-size control for touch. */
  large?: boolean;
}

/** Picks which of the radio's zones is scanned. Nothing for an SDR, which has no zones. */
function ZonePicker({ receiver, busy, onChange, large }: Props) {
  if (receiver.isSdr || receiver.zones.length === 0) return null;
  return (
    <TextField
      select
      fullWidth
      size={large ? 'medium' : 'small'}
      label={`${receiver.name} zone`}
      value={receiver.zone ?? ''}
      disabled={busy}
      onChange={e => onChange(Number(e.target.value))}
      sx={{ mb: 1.25, flexShrink: 0 }}
    >
      {receiver.zones.map((name, i) => <MenuItem key={i} value={i}>{name}</MenuItem>)}
    </TextField>
  );
}

export default memo(ZonePicker);
