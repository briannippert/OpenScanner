import { useContext } from 'react';
import { Chip, IconButton, Tooltip } from '@mui/material';
import Headphones from '@mui/icons-material/Headphones';
import type { Channel } from '../../types';
import { MuteContext } from './MuteContext';
import { SoloContext } from './SoloContext';

/** Listen to this channel only, in this browser tab. */
export function SoloButton({ channel }: { channel: Channel }) {
  const { solo, toggleSolo } = useContext(SoloContext);
  // The choice is remembered by id, which an unsaved channel doesn't have.
  if (channel.id == null) return null;
  const on = solo?.id === channel.id;
  const label = (on ? 'Stop soloing ' : 'Solo ') + channel.alphaTag;
  return <Tooltip title={on ? label : label + ' (only you hear the change)'}>
    <IconButton size="small" sx={{ p: 0.35 }} aria-label={label} aria-pressed={on}
      color={on ? 'primary' : 'default'} onClick={() => toggleSolo(channel)}>
      <Headphones sx={{ fontSize: 15 }} />
    </IconButton>
  </Tooltip>;
}

/** Says why everything else is silent, and ends the solo. */
export function SoloChip() {
  const { solo, clearSolo } = useContext(SoloContext);
  const { channels } = useContext(MuteContext);
  if (!solo) return null;
  const muted = channels.some(c => c.id === solo.id && c.effectiveMuted);
  const label = 'Solo: ' + solo.alphaTag + (muted ? ' · MUTED' : '');
  return <Tooltip title={muted
    ? 'This channel is muted for everyone, so you hear nothing. Click to hear all channels.'
    : 'You hear only this channel. Click to hear all channels.'}>
    <Chip size="small" icon={<Headphones />} label={label} color={muted ? 'warning' : 'primary'} variant="outlined"
      onClick={clearSolo} onDelete={clearSolo} aria-label={label + '. Hear all channels'}
      sx={{ fontWeight: 700, flexShrink: 1, minWidth: 64, maxWidth: { xs: '100%', sm: 220 } }} />
  </Tooltip>;
}
