import { useScanGroups } from '../../hooks/useScanGroups';
import ScanGroupManager from './ScanGroupManager';
import ChannelEditor from './ChannelEditor';
import React, { memo, useEffect, useMemo, useRef, useState } from 'react';
import {
    Button, List, ListItem, Tab, Tabs, TextField, useMediaQuery, IconButton,
    Box, Typography, MenuItem, Select,
    Switch, FormControlLabel,
} from '@mui/material';
import DeleteIcon from '@mui/icons-material/Delete';
import EditIcon from '@mui/icons-material/Edit';
import AddIcon from '@mui/icons-material/Add';
import LockIcon from '@mui/icons-material/Lock';
import RadioIcon from '@mui/icons-material/Radio';
import type { Channel, RadiosResponse } from '../../types';
import { useRadios } from '../../hooks/useRadios';
import { isOnRadio, receiverLabeler } from '../../lib/receivers';
import ChannelTransfer from './ChannelTransfer';
import StatusChip from '../common/StatusChip';
import FormDialog from '../common/FormDialog';
import ConfirmDialog from '../common/ConfirmDialog';
import EmptyState from '../common/EmptyState';

interface Props {
    open: boolean;
    onClose: () => void;
    channels: Channel[];
    onSave: (channel: Channel) => void | boolean | Promise<void | boolean>;
    onDelete: (id: number) => void;
    /** The radio that keeps its own channels, when there is one. */
    fromRadio?: string;
    /** Whether there are SDRs. With a radio as well, each channel is listened to by one or the other. */
    hasSdr?: boolean;
}

const MONO = '"Roboto Mono", ui-monospace, SFMono-Regular, Menlo, monospace';
const AUTO = '__auto__';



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
        <Box sx={{ display: 'flex', alignItems: 'center', gap: 0.5, flexWrap: 'wrap', minWidth: 0 }}>
            {marker}
            <Select
                size="small"
                value={pin ?? AUTO}
                onChange={e => onPin(e.target.value === AUTO ? null : String(e.target.value))}
                inputProps={{ 'aria-label': `SDR for ${channel.alphaTag}` }}
                sx={{ width: 132, maxWidth: "100%" }}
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

const ChannelManager: React.FC<Props> = ({ open, onClose, channels, onSave, onDelete, fromRadio, hasSdr = !fromRadio }) => {
    const scanGroups = useScanGroups(open);
    const bothReceivers = !!fromRadio && hasSdr;
    const radioOf = (ch: Channel | null) => (bothReceivers && ch && !isOnRadio(ch) ? undefined : fromRadio);
    const receiverOf = receiverLabeler(channels);
    const [editing, setEditing] = useState<Channel | null>(null);
    // Kept after the confirm closes so its text does not blank out during the fade.
    const [deleteTarget, setDeleteTarget] = useState<Channel | null>(null);
    const [confirmOpen, setConfirmOpen] = useState(false);

    // SDR placement is only worth showing once there is more than one dongle to choose from.
    const { radios, assign, updateRadio, refresh: refreshRadios, error: sdrError } = useRadios(open);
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

    const handleAdd = () => {
        setEditing({
            frequency: 0,
            alphaTag: '',
            description: '',
            license: '',
            type: 'RM',
            tone: '',
            mode: 'P25',
            p25Demodulation: 'auto',
            tag: '',
            avoid: false,
            ...(bothReceivers ? { receiver: 'SDR' } : {}),
        });
    };

    const scrollTop = useRef(0);
    const mobile = useMediaQuery('(max-width: 599px)');
    const [tab, setTab] = useState(0);
    const [query, setQuery] = useState('');
    const [group, setGroup] = useState('');
    const [status, setStatus] = useState('');
    const [sort, setSort] = useState('frequency');
    const groups = new Map(scanGroups.groups.map(g => [g.id, g]));
    const groupOf = (ch: Channel) => ch.groupId == null ? undefined : groups.get(ch.groupId);
    const groupName = (ch: Channel) => groupOf(ch)?.name ?? (ch.groupId == null ? 'Ungrouped' : 'Group ' + ch.groupId);
    const groupAvoid = (ch: Channel) => groupOf(ch)?.avoid ?? ch.groupAvoid;
    const words = query.trim().toLowerCase().split(/\s+/);
    const visible = channels.filter(ch => {
        if (group && String(ch.groupId ?? 'none') !== group) return false;
        if (status === 'avoided' && !ch.avoid && !groupAvoid(ch)) return false;
        if (status === 'priority' && !ch.highPriority) return false;
        if (status === 'included' && (ch.avoid || groupAvoid(ch))) return false;
        const fields = [ch.alphaTag, ch.frequency.toFixed(4), ch.frequency, ch.description,
            ch.city, ch.state, ch.mode, ch.tag, groupName(ch)].join(' ').toLowerCase();
        return words.every(word => fields.includes(word));
    }).sort((a, b) => {
        if (sort === 'name') return a.alphaTag.localeCompare(b.alphaTag, undefined, { numeric: true });
        if (sort === 'group') {
            const order = groupName(a).localeCompare(groupName(b));
            if (order) return order;
        }
        return a.frequency - b.frequency;
    });
    const list = useRef<HTMLUListElement | null>(null);
    useEffect(() => {
        scrollTop.current = 0;
        if (list.current) list.current.scrollTop = 0;
    }, [query, group, status, sort]);
    const restorePosition = React.useCallback((node: HTMLUListElement | null) => {
        list.current = node;
        if (node) node.scrollTop = scrollTop.current;
    }, []);
    const clearFilters = () => {
        setQuery('');
        setGroup('');
        setStatus('');
    };

    if (editing) {
        return <ChannelEditor channel={editing} groups={scanGroups.groups} bothReceivers={bothReceivers}
            fromRadio={fromRadio} radios={radios} radioError={sdrError} onUpdateRadio={updateRadio}
            onSave={onSave} onClose={() => setEditing(null)} />;
    }

    return (
        <FormDialog
            open={open}
            onClose={onClose}
            title="Manage Channels"
            icon={<RadioIcon />}
            maxWidth="lg"
            fullScreen={mobile}
            disableContentPadding
            actions={
                <>
                    <Button startIcon={<AddIcon />} variant="contained" color="primary" onClick={handleAdd}>Add Channel</Button>
                    <Box flexGrow={1} />
                    <Button onClick={onClose} color="inherit">Close</Button>
                </>
            }
        >
            <Box sx={{ height: mobile ? '100%' : 'min(72dvh, 780px)', display: 'flex', flexDirection: 'column', minHeight: 260 }}>
                <Tabs value={tab} onChange={(_, value) => setTab(value)} variant={mobile ? 'fullWidth' : 'standard'}
                    aria-label="Channel management" sx={{ borderBottom: 1, borderColor: 'divider', flexShrink: 0,
                        '& .MuiTab-root': { minWidth: 0, px: mobile ? 0.5 : 3, textTransform: 'none' } }}>
                    <Tab label={`Channels (${channels.length})`} />
                    <Tab label={`Groups (${groups.size})`} />
                    {hasSdr && <Tab label={mobile ? 'Transfer' : 'Import / export'} />}
                </Tabs>
                <Box hidden={tab !== 1} sx={{ overflow: 'auto', p: 2 }}><ScanGroupManager {...scanGroups} /></Box>
                {hasSdr && <Box hidden={tab !== 2} sx={{ overflow: 'auto', p: 2 }}><ChannelTransfer /></Box>}
                <Box sx={{ display: tab === 0 ? 'flex' : 'none', flexDirection: 'column', minHeight: 0, flex: 1 }}>
                    <Box sx={{ display: 'grid', gridTemplateColumns: { xs: 'repeat(3, minmax(0, 1fr))', md: '2fr 1fr 1fr 1fr' },
                        gap: 1, px: 2, pt: 2 }}>
                        <TextField size="small" type="search" label="Search channels" placeholder="Name, frequency, city or mode"
                            sx={{ gridColumn: { xs: '1 / -1', md: 'auto' } }}
                            value={query} onChange={e => setQuery(e.target.value)} />
                        <TextField select size="small" label="Group" value={group} onChange={e => setGroup(e.target.value)}
                            slotProps={{ select: { displayEmpty: true }, inputLabel: { shrink: true } }}>
                            <MenuItem value="">All</MenuItem>
                            <MenuItem value="none">Ungrouped</MenuItem>
                            {scanGroups.groups.map(g => <MenuItem key={g.id} value={String(g.id)}>{g.name}</MenuItem>)}
                        </TextField>
                        <TextField select size="small" label="Status" value={status} onChange={e => setStatus(e.target.value)}
                            slotProps={{ select: { displayEmpty: true }, inputLabel: { shrink: true } }}>
                            <MenuItem value="">All</MenuItem>
                            <MenuItem value="included">Included</MenuItem>
                            <MenuItem value="avoided">Avoided</MenuItem>
                            <MenuItem value="priority">High priority</MenuItem>
                        </TextField>
                        <TextField select size="small" label="Sort by" value={sort} onChange={e => setSort(e.target.value)}>
                            <MenuItem value="frequency">{mobile ? 'MHz' : 'Frequency'}</MenuItem>
                            <MenuItem value="name">Name</MenuItem>
                            <MenuItem value="group">Group</MenuItem>
                        </TextField>
                    </Box>
                    <Box sx={{ display: 'flex', alignItems: 'center', gap: 2, px: 2, minHeight: 38, borderBottom: 1, borderColor: 'divider' }}>
                        <Typography variant="caption" color="text.secondary" role="status">{visible.length} of {channels.length} channels</Typography>
                        {(query || group || status) && <Button size="small" onClick={clearFilters}>Clear filters</Button>}
                    </Box>
                    {showSdrs && sdrError && <Typography color="error" variant="body2" sx={{ mb: 1 }}>{sdrError}</Typography>}
                    {channels.length === 0 ? (
                        <EmptyState icon={<RadioIcon />} title="No channels yet" hint="Add a frequency to start scanning." />
                    ) : (
                        visible.length === 0 ? <EmptyState icon={<RadioIcon />} title="No matching channels" hint="Try clearing the filters." /> :
                        <List disablePadding
                            onScroll={event => { scrollTop.current = event.currentTarget.scrollTop; }}
                            ref={restorePosition}
                            sx={{ overflowY: 'auto' }}>
                            {visible.map(ch => (
                                <ListItem key={ch.id ?? ch.frequency} divider sx={{ display: 'grid', gap: 1,
                                    gridTemplateColumns: { xs: '1fr auto', md: 'minmax(0, 2fr) 128px minmax(0, 1fr) minmax(0, 1.5fr) auto' },
                                    '&:hover': { bgcolor: 'action.hover' } }}>
                                    <Box sx={{ minWidth: 0 }}>
                                        <Box display="flex" alignItems="center" gap={1}>
                                            <Typography variant="body2" fontWeight={700} noWrap title={ch.alphaTag}>{ch.alphaTag}</Typography>
                                            {ch.highPriority && <StatusChip label="Priority" tone="info" />}
                                            {!!ch.encryptionKeys?.length && <LockIcon titleAccess="Has encryption keys" fontSize="small" color="action" />}
                                        </Box>
                                        <Typography variant="caption" display="block" color="text.secondary" sx={{ overflowWrap: 'anywhere' }}>
                                            {[ch.description, [ch.city?.trim(), ch.state].filter(Boolean).join(', ')].filter(Boolean).join(' · ')}
                                        </Typography>
                                    </Box>
                                    <Box>
                                        <Typography variant="body2" color="primary" sx={{ fontFamily: MONO }}>{ch.frequency.toFixed(4)} MHz</Typography>
                                        <Typography variant="caption" color="text.secondary">{ch.mode}</Typography>
                                    </Box>
                                    <Typography variant="body2" color={groupAvoid(ch) ? 'warning.main' : 'text.secondary'} sx={{ overflowWrap: 'anywhere' }}>
                                        {groupName(ch)}{groupAvoid(ch) && ' · Group avoided'}
                                    </Typography>
                                    <Box sx={{ display: 'flex', gap: 0.5, alignItems: 'center', flexWrap: 'wrap', minWidth: 0 }}>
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
                                    </Box>
                                    <Box sx={{ display: 'flex', alignItems: 'center', justifyContent: 'flex-end', gridColumn: { xs: '1 / -1', md: 'auto' } }}>
                                        <FormControlLabel
                                            control={<Switch size="small" checked={ch.avoid} onChange={() => onSave({ ...ch, avoid: !ch.avoid })} name="avoid" color="warning" />}
                                            label="Avoid"
                                        />
                                        <IconButton onClick={() => setEditing(ch)} color="info" aria-label={`Edit ${ch.alphaTag}`}>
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
                </Box>
            </Box>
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
