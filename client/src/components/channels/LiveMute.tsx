import { useContext, useState } from 'react';
import { Button, IconButton, Menu, MenuItem, Tooltip, FormControlLabel, Switch } from '@mui/material';
import VolumeOff from '@mui/icons-material/VolumeOff';
import VolumeUp from '@mui/icons-material/VolumeUp';
import type { ScanGroup } from '../../hooks/useScanGroups';
import type { Channel } from '../../types';
import { MuteContext } from './MuteContext';

export function MutedLabel({ channel }: { channel?: Channel | null }) {
  const { channels } = useContext(MuteContext);
  return channel?.id && channels.some(c => c.id === channel.id && c.effectiveMuted) ? <> · MUTED</> : null;
}

export function GroupMuteButton({ group }: { group: ScanGroup }) {
  const { scanMutes, changeMute } = useContext(MuteContext);
  const muted = !!scanMutes.find(g => g.id === group.id)?.muted;
  const action = muted ? 'Unmute group' : 'Mute group';
  const Speaker = muted ? VolumeOff : VolumeUp;
  return <Tooltip title={action}>
    <IconButton size="small" aria-label={action + ' ' + group.name} aria-pressed={muted}
      color={muted ? 'warning' : 'default'} onClick={() => changeMute(group.id)}>
      <Speaker sx={{ fontSize: 17 }} />
    </IconButton>
  </Tooltip>;
}

export function MuteButton({ channel }: { channel: Channel }) {
  const { mutedGroups, scanMutes, changeMute } = useContext(MuteContext);
  const group = scanMutes.find(g => g.id === channel.groupId && g.muted)?.name
    ?? (mutedGroups.includes(channel.tag?.trim().toUpperCase()) ? channel.tag : undefined);
  const action = (channel.muted ? 'Unmute ' : 'Mute ') + channel.alphaTag;
  const label = group ? action + ' individually (muted by ' + group + ' group)' : action;
  return <Tooltip title={label}>
    <IconButton size="small" sx={{ p: 0.35 }} aria-label={label} aria-pressed={!!channel.muted}
      color={channel.effectiveMuted ? 'warning' : 'default'} onClick={() => changeMute(channel)}>
      {channel.effectiveMuted ? <VolumeOff fontSize="small" /> : <VolumeUp fontSize="small" />}
    </IconButton>
  </Tooltip>;
}

export function EditorMute({ channel, set }: { channel: Channel; set: (value: boolean) => void }) {
  const { channels, changeMute } = useContext(MuteContext);
  const saved = channel.id ? channels.find(c => c.id === channel.id) : undefined;
  return <FormControlLabel label={saved ? 'Mute Live Audio (applies immediately)' : 'Mute Live Audio'}
    control={<Switch checked={!!(saved ?? channel).muted} onChange={(_, value) => saved ? changeMute(saved) : set(value)} />} />;
}

export function GroupMenu() {
  const { channels, mutedGroups, scanMutes, changeMute } = useContext(MuteContext);
  const [anchor, open] = useState<HTMLElement | null>(null);
  const tags = new Map<string, { name: string; count: number }>();
  for (const channel of channels) {
    const name = channel.tag?.trim();
    if (!name) continue;
    const key = name.toUpperCase();
    const entry = tags.get(key) ?? { name, count: 0 };
    entry.count++;
    tags.set(key, entry);
  }
  for (const key of mutedGroups) if (!tags.has(key)) tags.set(key, { name: key, count: 0 });
  const count = channels.filter(c => c.effectiveMuted).length;
  return <>
    <Button size="small" color={count ? 'warning' : 'inherit'} onClick={e => open(e.currentTarget)}
      aria-haspopup="menu" aria-expanded={!!anchor} sx={{ fontSize: 11 }}>
      Mute groups{count ? ' · ' + count + ' muted' : ''}
    </Button>
    <Menu anchorEl={anchor} open={!!anchor} onClose={() => open(null)}>
      {scanMutes.map(g => <MenuItem key={'scan-' + g.id} role="menuitemcheckbox" aria-checked={!!g.muted}
        sx={{ gap: 1 }} onClick={() => changeMute(g.id)}>
        {g.muted ? <VolumeOff color="warning" /> : <VolumeUp />} Group · {g.name} ({channels.filter(c => c.groupId === g.id).length})
      </MenuItem>)}
      {!scanMutes.length && !tags.size && <MenuItem disabled>Assign channel tags to create groups</MenuItem>}
      {[...tags].sort(([a], [b]) => a.localeCompare(b)).map(([key, item]) => {
        const muted = mutedGroups.includes(key);
        return <MenuItem key={key} role="menuitemcheckbox" aria-checked={muted} sx={{ gap: 1 }}
          onClick={() => changeMute(key)}>
          {muted ? <VolumeOff color="warning" /> : <VolumeUp />} Tag · {item.name} ({item.count})
        </MenuItem>;
      })}
      <MenuItem disabled={!count && !mutedGroups.length && !scanMutes.some(g => g.muted)} onClick={() => { changeMute(); open(null); }}>Unmute all</MenuItem>
    </Menu>
  </>;
}
