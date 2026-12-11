import React, { memo, useEffect, useMemo, useState } from 'react';
import {
    Button, List, ListItem, ListItemText, IconButton,
    TextField, Box, Typography, MenuItem, Select, FormControl, InputLabel,
    Switch, FormControlLabel, FormGroup,
} from '@mui/material';
import DeleteIcon from '@mui/icons-material/Delete';
import EditIcon from '@mui/icons-material/Edit';
import AddIcon from '@mui/icons-material/Add';
import LockIcon from '@mui/icons-material/Lock';
import RadioIcon from '@mui/icons-material/Radio';
import SettingsInputAntennaIcon from '@mui/icons-material/SettingsInputAntenna';
import type { Channel, RadiosResponse } from '../../types';
import { useRadios } from '../../hooks/useRadios';
import { isOnRadio, receiverLabeler } from '../../lib/receivers';
import { keyListError, keysForMode, keyTypesForMode } from '../../lib/channelKeys';
import ChannelKeysEditor from './ChannelKeysEditor';
import ChannelTransfer from './ChannelTransfer';
import StatusChip from '../common/StatusChip';
import FormDialog from '../common/FormDialog';
import ConfirmDialog from '../common/ConfirmDialog';
import EmptyState from '../common/EmptyState';

interface Props {
    open: boolean;
    onClose: () => void;
    channels: Channel[];
    onSave: (channel: Channel) => void;
    onDelete: (id: number) => void;
    onImported?: () => void;
    /** The radio that keeps its own channels, when there is one. */
    fromRadio?: string;
    /** Whether there are SDRs. With a radio as well, each channel is listened to by one or the other. */
    hasSdr?: boolean;
}

const FORM_ID = 'channel-form';
const MONO = '"Roboto Mono", ui-monospace, SFMono-Regular, Menlo, monospace';
const AUTO = '__auto__';
type ScanGroup = { id: number; name: string; avoid: boolean };


/** Where the plan puts each channel: SDR label and role, and whether it was auto-placed or left out. */
const placementByChannel = (radios: RadiosResponse | null) => {
    const map = new Map<number, { label: string; role: string; autoPlaced: boolean; unscanned: boolean }>();
    if (!radios) return map;
    const auto = new Set(radios.plan.autoPlacedChannelIds);
    for (const d of radios.plan.devices)
        for (const id of d.channelIds)
            map.set(id, { label: d.label, role: d.role, autoPlaced: auto.has(id), unscanned: false });
    for (const id of radios.plan.unscannedChannelIds)
        map.set(id, { label: '', role: 'Idle', autoPlaced: false, unscanned: true });
    return map;
};

/**
 * Which SDR carries a channel. In Manual mode it is a picker that pins the channel (Auto
 * leaves it to the planner); in Auto mode it just shows where the planner put it.
 */
const SdrPlacement: React.FC<{
    channel: Channel;
    radios: RadiosResponse;
    pin: string | null;
    placement?: { label: string; role: string; autoPlaced: boolean; unscanned: boolean };
    onPin: (deviceId: string | null) => void;
}> = ({ channel, radios, pin, placement, onPin }) => {
    const role = placement?.role === 'FastScan' ? 'fast' : placement?.role === 'Hop' ? 'hop' : null;
    const marker = placement?.unscanned
        ? <StatusChip label="NOT SCANNED" tone="error" sx={{ fontSize: 10 }} />
        : placement?.autoPlaced && radios.mode === 'manual'
            ? <StatusChip label={`AUTO → ${placement.label}`} tone="info" sx={{ fontSize: 10 }} />
            : null;

    if (radios.mode === 'auto') {
        if (channel.avoid || !placement) return null;
        return placement.unscanned
            ? marker
            : <StatusChip label={`${placement.label}${role ? ` · ${role}` : ''}`} tone="muted" sx={{ fontSize: 10 }} />;
    }

    return (
        <Box sx={{ display: 'flex', alignItems: 'center', gap: 1 }}>
            {marker}
            <Select
                size="small"
                value={pin ?? AUTO}
                onChange={e => onPin(e.target.value === AUTO ? null : String(e.target.value))}
                inputProps={{ 'aria-label': `SDR for ${channel.alphaTag}` }}
                sx={{ minWidth: 120 }}
            >
                <MenuItem value={AUTO}>Auto</MenuItem>
                {radios.devices.map(d => (
                    <MenuItem key={d.id} value={d.id} disabled={!d.attached || !d.enabled}>
                        {d.label}{!d.attached ? ' (unplugged)' : !d.enabled ? ' (disabled)' : ''}
                    </MenuItem>
                ))}
                {/* A pin to a dongle that has been forgotten still shows, rather than reading as Auto. */}
                {pin && !radios.devices.some(d => d.id === pin) && <MenuItem value={pin} disabled>{pin}</MenuItem>}
            </Select>
        </Box>
    );
};

const ChannelManager: React.FC<Props> = ({ open, onClose, channels, onSave, onDelete, onImported, fromRadio, hasSdr = !fromRadio }) => {
    const [groups, setGroups] = useState<ScanGroup[]>([]);
    const [groupName, setGroupName] = useState('');
    const [groupError, setGroupError] = useState('');
    const refreshGroups = async () => {
        try { const r = await fetch('/api/scan-groups'); if (!r.ok) throw new Error(); const data = await r.json(); if (!Array.isArray(data)) throw new Error(); setGroups(data); }
        catch { setGroupError('Could not load scan groups.'); }
    };
    useEffect(() => { if (!open) return; const refresh = () => void refreshGroups(); refresh(); window.addEventListener('scan-groups-changed', refresh); return () => window.removeEventListener('scan-groups-changed', refresh); }, [open]);
    const changeGroup = async (method: string, group?: ScanGroup, name?: string) => {
        try {
            const r = await fetch(`/api/scan-groups${group ? `/${group.id}` : ''}`, {
                method, headers: { 'Content-Type': 'application/json' },
                ...(method !== 'DELETE' ? { body: JSON.stringify({ name: name ?? group?.name, avoid: group?.avoid ?? false }) } : {}),
            });
            if (!r.ok) throw new Error();
            setGroupError(''); await refreshGroups(); window.dispatchEvent(new Event('scan-groups-changed'));
        } catch { setGroupError('Could not save scan group.'); }
    };
    const bothReceivers = !!fromRadio && hasSdr;
    const radioOf = (ch: Channel | null) => (bothReceivers && ch && !isOnRadio(ch) ? undefined : fromRadio);
    const receiverOf = receiverLabeler(channels);
    const [editing, setEditing] = useState<Channel | null>(null);
    const [isFormOpen, setIsFormOpen] = useState(false);
    // Kept after the confirm closes so its text does not blank out during the fade.
    const [deleteTarget, setDeleteTarget] = useState<Channel | null>(null);
    const [confirmOpen, setConfirmOpen] = useState(false);

    // SDR placement is only worth showing once there is more than one dongle to choose from.
    const { radios, assign, refresh: refreshRadios, error: sdrError } = useRadios(open);
    // An edit, delete or Avoid toggle re-plans on the server; re-read once the list updates.
    useEffect(() => {
        if (!open) return;
        const id = setTimeout(() => void refreshRadios(), 400);
        return () => clearTimeout(id);
    }, [open, channels, refreshRadios]);
    const showSdrs = !!radios && radios.devices.length > 1;
    const placement = useMemo(() => placementByChannel(radios), [radios]);
    // Pins set here, until the channel list passed in catches up with the server.
    const [pins, setPins] = useState<Record<number, string | null>>({});
    const pinOf = (ch: Channel) => (ch.id != null && ch.id in pins ? pins[ch.id] : ch.sdrDeviceId ?? null);
    const handlePin = async (ch: Channel, deviceId: string | null) => {
        if (ch.id == null) return;
        if (await assign([ch.id], deviceId)) setPins(p => ({ ...p, [ch.id!]: deviceId }));
    };

    const handleEdit = (channel: Channel) => {
        setEditing(channel);
        setIsFormOpen(true);
    };

    const handleAdd = () => {
        setEditing({
            frequency: 0,
            alphaTag: '',
            description: '',
            license: '',
            type: 'RM',
            tone: '',
            mode: 'P25',
            tag: '',
            avoid: false,
            dmrSlot: undefined,
            dmrColorCode: undefined,
            dmrTalkgroup: undefined,
            ...(bothReceivers ? { receiver: 'SDR' } : {}),
        } as Channel);
        setIsFormOpen(true);
    };

    const handleFormClose = () => {
        setIsFormOpen(false);
        setEditing(null);
    };

    const handleFormSave = (e: React.FormEvent) => {
        e.preventDefault();
        if (editing) {
            // Entries for another mode stay in the form while modes are being tried out, but aren't saved.
            const keys = keysForMode(editing.encryptionKeys, editing.mode);
            if (keyListError(keys)) return;
            onSave({ ...editing, encryptionKeys: keys });
            handleFormClose();
        }
    };

    const handleChange = (field: keyof Channel, value: string | number | boolean) => {
        if (!editing) return;
        const coerced = value === '' ? undefined : value;
        setEditing({ ...editing, [field]: coerced });
    };

    if (isFormOpen && editing) {
        // The radio's limits, and what is said about it, only concern its own channels.
        const onRadio = radioOf(editing);
        const wasOnRadio = !!editing.id && channels.some(c => c.id === editing.id && isOnRadio(c));
        return (
            <FormDialog
                open
                onClose={handleFormClose}
                title={editing.id ? 'Edit Channel' : 'Add Channel'}
                icon={<SettingsInputAntennaIcon />}
                actions={
                    <>
                        <Button onClick={handleFormClose} color="inherit">Cancel</Button>
                        <Button type="submit" form={FORM_ID} variant="contained" color="primary">Save</Button>
                    </>
                }
            >
                <Box component="form" id={FORM_ID} onSubmit={handleFormSave} display="flex" flexDirection="column" gap={2} mt={1}>
                    <TextField label="Name" value={editing.alphaTag} onChange={e => handleChange('alphaTag', e.target.value)} required autoFocus
                        inputProps={onRadio ? { maxLength: 16 } : undefined}
                        helperText={onRadio && (!editing.id || wasOnRadio || !bothReceivers) && (editing.id
                            ? `Saved on the ${onRadio}, in every zone with this channel. A new frequency or mode makes it receive only.`
                            : `Saved on the ${onRadio}, in the zone being scanned, as a receive-only channel.`)} />
                    {bothReceivers && (
                        <TextField select label="Listen with" value={onRadio ? 'DM1701' : 'SDR'}
                            onChange={e => setEditing({ ...editing, receiver: e.target.value as Channel['receiver'] })}
                            helperText={wasOnRadio === !!onRadio ? undefined : onRadio
                                ? (editing.id
                                    ? `If the zone being scanned has this frequency, the ${fromRadio}'s own settings for it are used. Otherwise it is added there, receive only.`
                                    : undefined)
                                : wasOnRadio ? `The ${fromRadio} skips it. Nothing stored on the radio changes.` : undefined}>
                            <MenuItem value="DM1701">{fromRadio}</MenuItem>
                            <MenuItem value="SDR">RTL-SDR</MenuItem>
                        </TextField>
                    )}
                    <TextField
                        label="Frequency (MHz)"
                        type="number"
                        inputProps={{ step: '0.0001' }}
                        value={editing.frequency}
                        onChange={e => handleChange('frequency', parseFloat(e.target.value))}
                        required
                    />
                    <TextField label="Description" value={editing.description} onChange={e => handleChange('description', e.target.value)} />
                    <Box display="flex" gap={2}>
                        <FormControl sx={{ flex: 1 }}>
                            <InputLabel>Mode</InputLabel>
                            <Select value={editing.mode} label="Mode" onChange={e => {
                                // On the radio the tone field also holds a P25 NAC, which means nothing in another mode.
                                const sameKind = [e.target.value, editing.mode].every(m => m === 'NFM' || m === 'FM');
                                setEditing({ ...editing, mode: e.target.value, ...(onRadio && !sameKind ? { tone: '' } : {}) });
                            }}>
                                <MenuItem value="P25">P25 (Digital)</MenuItem>
                                <MenuItem value="DMR">DMR (Digital)</MenuItem>
                                <MenuItem value="NFM">NFM (Analog)</MenuItem>
                                {!['P25', 'DMR', 'NFM'].includes(editing.mode) && <MenuItem value={editing.mode}>{editing.mode}</MenuItem>}
                            </Select>
                        </FormControl>
                        {!(onRadio && !['P25', 'NFM', 'FM'].includes(editing.mode)) && <TextField
                            label={onRadio && editing.mode === 'P25' ? 'NAC' : 'Tone'}
                            value={editing.tone ?? ''}
                            onChange={e => handleChange('tone', e.target.value)}
                            sx={{ flex: 1 }}
                            placeholder={onRadio && editing.mode === 'P25' ? 'e.g. 293, empty for any' : 'e.g. 100.0'}
                        />}
                    </Box>
                    {(editing.mode === 'NFM' || editing.mode === 'FM') && (
                        <FormControl>
                            <InputLabel>Bandwidth</InputLabel>
                            <Select
                                value={editing.bandwidth ?? ''}
                                label="Bandwidth"
                                displayEmpty
                                onChange={e => handleChange('bandwidth', e.target.value as string)}
                            >
                                <MenuItem value="">Default ({editing.mode === 'FM' ? 'wide' : 'narrow'})</MenuItem>
                                <MenuItem value="narrow">Narrow: 12.5 kHz (most systems since 2013)</MenuItem>
                                <MenuItem value="wide">Wide: 25 kHz</MenuItem>
                            </Select>
                        </FormControl>
                    )}
                    {editing.mode === 'DMR' && (
                        <Box display="flex" gap={2}>
                            <FormControl sx={{ flex: 1 }}>
                                <InputLabel>Slot</InputLabel>
                                <Select
                                    value={editing.dmrSlot?.toString() ?? (onRadio ? '1' : '')}
                                    label="Slot"
                                    onChange={e => handleChange('dmrSlot', e.target.value === '' ? '' : Number(e.target.value))}
                                >
                                    {!onRadio && <MenuItem value="">Any</MenuItem>}
                                    <MenuItem value="1">Slot 1</MenuItem>
                                    <MenuItem value="2">Slot 2</MenuItem>
                                </Select>
                            </FormControl>
                            <TextField
                                label="Color Code (0–15)"
                                type="number"
                                inputProps={{ min: 0, max: 15 }}
                                value={editing.dmrColorCode ?? ''}
                                onChange={e => handleChange('dmrColorCode', e.target.value === '' ? '' : Number(e.target.value))}
                                sx={{ flex: 1 }}
                                placeholder="0–15"
                            />
                            {!onRadio && <TextField
                                label="Talkgroup ID"
                                type="number"
                                inputProps={{ min: 0 }}
                                value={editing.dmrTalkgroup ?? ''}
                                onChange={e => handleChange('dmrTalkgroup', e.target.value === '' ? '' : Number(e.target.value))}
                                sx={{ flex: 1 }}
                                placeholder="e.g. 1234"
                            />}
                        </Box>
                    )}
                    {!onRadio && keyTypesForMode(editing.mode).length > 0 && (
                        <ChannelKeysEditor
                            mode={editing.mode}
                            keys={keysForMode(editing.encryptionKeys, editing.mode)}
                            onChange={encryptionKeys => setEditing({ ...editing, encryptionKeys })}
                        />
                    )}
                    <Box display="flex" gap={2}>
                        <TextField
                            label="City"
                            value={editing.city ?? ''}
                            onChange={e => handleChange('city', e.target.value)}
                            sx={{ flex: 2 }}
                            helperText="Grounds AI address lookups for calls on this channel"
                        />
                        <TextField
                            label="State"
                            value={editing.state ?? ''}
                            onChange={e => handleChange('state', e.target.value)}
                            sx={{ flex: 1 }}
                            inputProps={{ maxLength: 32 }}
                        />
                    </Box>
                    <Box display="flex" gap={2}>
                        <TextField label="License" value={editing.license} onChange={e => handleChange('license', e.target.value)} sx={{ flex: 1 }} />
                        <TextField label="Tag" value={editing.tag} onChange={e => handleChange('tag', e.target.value)} sx={{ flex: 1 }} />
                    </Box>
                    <TextField select label="Scan group" value={editing.groupId ?? ''}
                        onChange={e => setEditing({ ...editing, groupId: e.target.value === '' ? null : Number(e.target.value) })}>
                        <MenuItem value="">Ungrouped</MenuItem>
                        {groups.map(g => <MenuItem key={g.id} value={g.id}>{g.name}</MenuItem>)}
                    </TextField>
                    <FormGroup>
                        {!onRadio && <FormControlLabel
                            control={<Switch checked={!!editing.highPriority} onChange={e => handleChange('highPriority', e.target.checked)} />}
                            label="High priority (prefer continuous wideband scanning)"
                        />}
                        <FormControlLabel
                            control={<Switch checked={editing.avoid} onChange={e => handleChange('avoid', e.target.checked)} />}
                            label="Avoid Channel"
                        />
                    </FormGroup>
                </Box>
            </FormDialog>
        );
    }

    return (
        <FormDialog
            open={open}
            onClose={onClose}
            title="Manage Channels"
            icon={<RadioIcon />}
            maxWidth="md"
            actions={
                <>
                    <Button startIcon={<AddIcon />} variant="contained" color="primary" onClick={handleAdd}>Add Channel</Button>
                    <Box flexGrow={1} />
                    <Button onClick={onClose} color="inherit">Close</Button>
                </>
            }
        >
            <Box sx={{ mb: 2, p: 2, border: 1, borderColor: 'divider', borderRadius: 2, bgcolor: 'background.default' }}>
                <Typography variant="subtitle1" fontWeight={700}>Scan groups</Typography>
                <Typography variant="body2" color="text.secondary" sx={{ mb: 1.5 }}>Organize channels and control which groups are scanned.</Typography>
                {groupError && <Typography color="error">{groupError}</Typography>}
                <Box display="flex" gap={1}>
                    <TextField size="small" label="New group" value={groupName} onChange={e => setGroupName(e.target.value)} />
                    <Button disabled={!groupName.trim()} onClick={() => { void changeGroup('POST', undefined, groupName); setGroupName(''); }}>Add group</Button>
                </Box>
                {groups.map(g => <Box key={g.id} display="flex" alignItems="center" gap={1} sx={{ mt: 1, p: 1, border: 1, borderColor: 'divider', borderRadius: 1, flexWrap: 'wrap' }}>
                    <TextField size="small" label="Group name" defaultValue={g.name} key={`${g.id}-${g.name}`}
                        onBlur={e => { if (e.target.value.trim() && e.target.value.trim() !== g.name) void changeGroup('PUT', g, e.target.value); }} />
                    <FormControlLabel label="Avoid group" control={<Switch checked={g.avoid} onChange={e => void changeGroup('PUT', { ...g, avoid: e.target.checked })} />} />
                    <IconButton aria-label={`Delete group ${g.name}`} onClick={() => { if (window.confirm(`Delete group ${g.name}? Channels will become ungrouped.`)) void changeGroup('DELETE', g); }}><DeleteIcon /></IconButton>
                </Box>)}
            </Box>
            {hasSdr && <ChannelTransfer onImported={() => onImported?.()} />}
            {showSdrs && sdrError && <Typography color="error" variant="body2" sx={{ mb: 1 }}>{sdrError}</Typography>}
            {channels.length === 0 ? (
                <EmptyState icon={<RadioIcon />} title="No channels yet" hint="Add a frequency to start scanning." />
            ) : (
                <List>
                    {channels.map((ch) => (
                        <ListItem key={ch.id || ch.frequency} divider>
                            <ListItemText
                                primary={
                                    <Box display="flex" alignItems="center" gap={2}>
                                        <Typography variant="subtitle1" fontWeight="bold">{ch.alphaTag}</Typography>
                                        <Typography variant="body2" color="primary" sx={{ fontFamily: MONO }}>{ch.frequency.toFixed(4)}</Typography>
                                        {!!ch.encryptionKeys?.length && <LockIcon titleAccess="Has encryption keys" fontSize="small" color="action" />}
                                    </Box>
                                }
                                secondary={[ch.description, [ch.city, ch.state].filter(Boolean).join(', ')].filter(Boolean).join(' · ')}
                            />
                            <Box sx={{ display: 'flex', alignItems: 'center', gap: 1 }}>
                                {receiverOf && <StatusChip label={receiverOf(ch)} tone="muted" sx={{ fontSize: 10 }} />}
                                {showSdrs && radios && !(bothReceivers && isOnRadio(ch)) && (
                                    <SdrPlacement
                                        channel={ch}
                                        radios={radios}
                                        pin={pinOf(ch)}
                                        placement={ch.id != null ? placement.get(ch.id) : undefined}
                                        onPin={deviceId => void handlePin(ch, deviceId)}
                                    />
                                )}
                                <FormControlLabel
                                    control={<Switch checked={ch.avoid} onChange={() => onSave({ ...ch, avoid: !ch.avoid })} name="avoid" color="warning" />}
                                    label="Avoid"
                                />
                                <IconButton onClick={() => handleEdit(ch)} color="info" aria-label={`Edit ${ch.alphaTag}`}>
                                    <EditIcon />
                                </IconButton>
                                <IconButton onClick={() => { setDeleteTarget(ch); setConfirmOpen(true); }} color="error" aria-label={`Delete ${ch.alphaTag}`}>
                                    <DeleteIcon />
                                </IconButton>
                            </Box>
                        </ListItem>
                    ))}
                </List>
            )}
            <ConfirmDialog
                open={confirmOpen}
                title="Delete channel?"
                onConfirm={() => { setConfirmOpen(false); if (deleteTarget?.id) onDelete(deleteTarget.id); }}
                onCancel={() => setConfirmOpen(false)}
            >
                This removes <strong>{deleteTarget?.alphaTag || `${deleteTarget?.frequency} MHz`}</strong> from
                {' '}{radioOf(deleteTarget) ? `this zone, and from the ${fromRadio} if no other zone has it` : 'the scan list'}.
                {bothReceivers && !radioOf(deleteTarget) && ` If the ${fromRadio}'s zone has this frequency, the radio listens to it again.`} Recordings already made on it are kept.
            </ConfirmDialog>
        </FormDialog>
    );
};

// Memoized: the app re-renders on every scanner state update, which rarely changes these props.
export default memo(ChannelManager);
