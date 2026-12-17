import React, { memo, useEffect, useMemo, useRef, useState } from 'react';
import {
    Box, Typography, TextField, Select, MenuItem, List, ListItem, ListItemButton, Divider, Chip,
    Button, FormControl, InputLabel, Alert, InputAdornment, IconButton, Tooltip, useMediaQuery,
} from '@mui/material';
import { useTheme } from '@mui/material/styles';
import BadgeIcon from '@mui/icons-material/Badge';
import FileDownloadIcon from '@mui/icons-material/FileDownload';
import FileUploadIcon from '@mui/icons-material/FileUpload';
import SearchIcon from '@mui/icons-material/Search';
import ClearIcon from '@mui/icons-material/Clear';
import DeleteOutlineIcon from '@mui/icons-material/DeleteOutline';
import CheckIcon from '@mui/icons-material/Check';
import AddIcon from '@mui/icons-material/Add';
import type { RadioAlias, AliasCandidate } from '../../types';
import FormDialog from '../common/FormDialog';
import EmptyState from '../common/EmptyState';

interface Props {
    open: boolean;
    onClose: () => void;
    candidates: AliasCandidate[];
    aliases: RadioAlias[];
    onSave: (alias: RadioAlias) => void;
    onDelete: (id: number) => void;
    /** Additive import (fills blanks, never overwrites); returns the count added. */
    onImport: (list: RadioAlias[]) => Promise<number>;
    /** Called when the dialog opens, to (re)load discovered candidates. */
    onOpened: () => void;
}

type Kind = 'SRC' | 'TG';
const KINDS: Kind[] = ['SRC', 'TG'];

interface ChannelRef { alphaTag: string; frequency: number }
interface Row { value: number; count?: number; lastSeen?: string; alias?: RadioAlias }
interface ChannelEntry extends ChannelRef {
    key: string;
    rows: Record<Kind, Row[]>;
    named: number;
    total: number;
}

const isImportableAlias = (a: unknown): a is RadioAlias => {
    if (typeof a !== 'object' || a === null) return false;
    const o = a as Record<string, unknown>;
    return (o.kind === 'SRC' || o.kind === 'TG')
        && typeof o.value === 'number'
        && typeof o.name === 'string' && o.name.trim().length > 0
        && typeof o.alphaTag === 'string'
        && typeof o.frequency === 'number';
};

const MONO = '"Roboto Mono", ui-monospace, SFMono-Regular, Menlo, monospace';
const chKey = (alphaTag: string, frequency: number) => `${alphaTag}|${frequency.toFixed(4)}`;
const channelLabel = (c: ChannelRef) => `${c.alphaTag || '(unnamed)'} — ${c.frequency.toFixed(4)} MHz`;
const KIND_LABEL: Record<Kind, string> = { SRC: 'Source IDs (SRC)', TG: 'Talkgroups (TG)' };
const KIND_COLOR: Record<Kind, 'warning' | 'info'> = { SRC: 'warning', TG: 'info' };

const shortDate = (ts?: string): string => {
    if (!ts) return '';
    // SQLite UTC "yyyy-MM-dd HH:mm:ss" — mark as UTC then show locale date.
    const d = new Date(ts.includes('T') ? ts : ts.replace(' ', 'T') + 'Z');
    return isNaN(d.getTime()) ? '' : d.toLocaleDateString([], { month: 'short', day: 'numeric' });
};

/** One SRC/TG row: editable name, saves on blur/Enter, clear or trash to delete. */
const AliasRow: React.FC<{
    kind: Kind;
    row: Row;
    channel: ChannelRef;
    onSave: (alias: RadioAlias) => void;
    onDelete: (id: number) => void;
}> = ({ kind, row, channel, onSave, onDelete }) => {
    const { value, count, lastSeen, alias } = row;
    // null = not editing; show the saved name.
    const [draft, setDraft] = useState<string | null>(null);
    const [saved, setSaved] = useState(false);
    const timer = useRef<ReturnType<typeof setTimeout> | undefined>(undefined);
    useEffect(() => () => clearTimeout(timer.current), []);

    const flashSaved = () => {
        setSaved(true);
        clearTimeout(timer.current);
        timer.current = setTimeout(() => setSaved(false), 1500);
    };

    const current = alias?.name ?? '';
    const commit = () => {
        const name = (draft ?? current).trim();
        setDraft(null);
        if (name === current) return;
        if (name) onSave({ id: alias?.id, kind, value, name, alphaTag: channel.alphaTag, frequency: channel.frequency });
        else if (alias?.id != null) onDelete(alias.id);
        else return;
        flashSaved();
    };

    const named = !!alias;
    return (
        <ListItem divider sx={{ gap: 1, pr: 1 }} data-testid={`alias-row-${kind}-${value}`}>
            <Box sx={{ minWidth: 96 }}>
                <Typography sx={{ fontFamily: MONO, fontWeight: 700, color: named ? 'text.primary' : 'text.secondary' }}>
                    {value}
                </Typography>
                <Typography variant="caption" color="text.secondary">
                    {count != null ? `${count}×` : 'not seen recently'}{lastSeen ? ` · ${shortDate(lastSeen)}` : ''}
                </Typography>
            </Box>
            <TextField
                size="small"
                placeholder="Name this ID"
                fullWidth
                value={draft ?? current}
                onChange={e => setDraft(e.target.value)}
                onBlur={commit}
                onKeyDown={e => {
                    if (e.key === 'Enter') (e.target as HTMLInputElement).blur();
                    if (e.key === 'Escape' && draft !== null) { e.stopPropagation(); setDraft(null); }
                }}
                slotProps={{
                    htmlInput: { 'aria-label': `${kind} ${value} name` },
                    input: {
                        sx: named ? { fontWeight: 600 } : undefined,
                        endAdornment: saved ? (
                            <InputAdornment position="end">
                                <CheckIcon fontSize="small" color="success" aria-label="Saved" />
                            </InputAdornment>
                        ) : undefined,
                    },
                }}
            />
            <Tooltip title={named ? 'Remove alias' : ''}>
                <span>
                    <IconButton
                        size="small"
                        aria-label={`Remove alias for ${kind} ${value}`}
                        disabled={alias?.id == null}
                        sx={{ visibility: named ? 'visible' : 'hidden' }}
                        onClick={() => { if (alias?.id != null) { setDraft(null); onDelete(alias.id); } }}
                    >
                        <DeleteOutlineIcon fontSize="small" />
                    </IconButton>
                </span>
            </Tooltip>
        </ListItem>
    );
};

/** Inline "add an ID by hand" form, for IDs that haven't keyed up recently. */
const AddAliasForm: React.FC<{
    kind: Kind;
    channel: ChannelEntry;
    onSave: (alias: RadioAlias) => void;
}> = ({ kind, channel, onSave }) => {
    const [id, setId] = useState('');
    const [name, setName] = useState('');
    const idRef = useRef<HTMLInputElement>(null);
    const valid = /^\d+$/.test(id.trim()) && name.trim().length > 0;

    const submit = (e: React.FormEvent) => {
        e.preventDefault();
        if (!valid) return;
        const value = Number(id.trim());
        const existing = channel.rows[kind].find(r => r.value === value)?.alias;
        onSave({
            id: existing?.id, kind, value, name: name.trim(),
            alphaTag: channel.alphaTag, frequency: channel.frequency,
        });
        setId('');
        setName('');
        idRef.current?.focus();
    };

    return (
        <Box component="form" onSubmit={submit} sx={{ display: 'flex', gap: 1, alignItems: 'center', px: 2, pb: 1 }}>
            <TextField
                size="small"
                placeholder={kind === 'SRC' ? 'Radio ID' : 'Talkgroup'}
                value={id}
                onChange={e => setId(e.target.value.replace(/[^\d]/g, ''))}
                inputRef={idRef}
                sx={{ width: 120, flexShrink: 0 }}
                slotProps={{ htmlInput: { inputMode: 'numeric', 'aria-label': `New ${kind} ID`, style: { fontFamily: MONO } } }}
            />
            <TextField
                size="small"
                placeholder="Display name"
                fullWidth
                value={name}
                onChange={e => setName(e.target.value)}
                slotProps={{ htmlInput: { 'aria-label': `New ${kind} name` } }}
            />
            <Button type="submit" variant="outlined" size="small" startIcon={<AddIcon />} disabled={!valid} sx={{ flexShrink: 0 }}>
                Add
            </Button>
        </Box>
    );
};

const SectionHeader: React.FC<{ kind: Kind }> = ({ kind }) => (
    <Divider textAlign="left" sx={{ mb: 1 }}>
        <Chip label={KIND_LABEL[kind]} size="small" color={KIND_COLOR[kind]} variant="outlined" />
    </Divider>
);

const AliasManager: React.FC<Props> = ({ open, onClose, candidates, aliases, onSave, onDelete, onImport, onOpened }) => {
    const [selKey, setSelKey] = useState('');
    const [query, setQuery] = useState('');
    const [message, setMessage] = useState<string | null>(null);
    const fileInputRef = useRef<HTMLInputElement>(null);
    const theme = useTheme();
    const wide = useMediaQuery(theme.breakpoints.up('md'));

    // Reload discovered candidates whenever the dialog opens (side effect only).
    useEffect(() => { if (open) onOpened(); }, [open, onOpened]);

    const handleExport = () => {
        const data = aliases.map(({ kind, value, name, alphaTag, frequency }) => ({ kind, value, name, alphaTag, frequency }));
        const blob = new Blob([JSON.stringify(data, null, 2)], { type: 'application/json' });
        const url = URL.createObjectURL(blob);
        const a = document.createElement('a');
        a.href = url;
        a.download = 'openscanner-aliases.json';
        a.click();
        // Revoked later: revoking straight after click() can cancel the download in Firefox and Safari.
        setTimeout(() => URL.revokeObjectURL(url), 1000);
    };

    const handleImportFile = async (e: React.ChangeEvent<HTMLInputElement>) => {
        const file = e.target.files?.[0];
        e.target.value = ''; // let the same file be re-selected later
        if (!file) return;
        try {
            const parsed: unknown = JSON.parse(await file.text());
            const list = ((Array.isArray(parsed) ? parsed : []) as unknown[]).filter(isImportableAlias);
            if (list.length === 0) { setMessage('No valid aliases found in that file.'); return; }
            const added = await onImport(list);
            setMessage(`Imported ${added} new alias${added === 1 ? '' : 'es'}; existing names were kept.`);
        } catch {
            setMessage('Could not read that file as JSON.');
        }
    };

    // Channels = union of channels with candidates and/or aliases, each with merged SRC/TG rows.
    const channels = useMemo<ChannelEntry[]>(() => {
        const map = new Map<string, { ref: ChannelRef; vals: Record<Kind, Map<number, Row>> }>();
        const entry = (alphaTag: string, frequency: number) => {
            const key = chKey(alphaTag, frequency);
            let e = map.get(key);
            if (!e) { e = { ref: { alphaTag, frequency }, vals: { SRC: new Map(), TG: new Map() } }; map.set(key, e); }
            return e;
        };
        for (const c of candidates) {
            entry(c.alphaTag, c.frequency).vals[c.kind].set(c.value, { value: c.value, count: c.count, lastSeen: c.lastSeen });
        }
        for (const a of aliases) {
            const vals = entry(a.alphaTag, a.frequency).vals[a.kind];
            vals.set(a.value, { ...(vals.get(a.value) ?? { value: a.value }), alias: a });
        }
        const sortRows = (m: Map<number, Row>) =>
            [...m.values()].sort((x, y) => (y.count ?? 0) - (x.count ?? 0) || x.value - y.value);
        return [...map.entries()]
            .map(([key, { ref, vals }]) => {
                const rows = { SRC: sortRows(vals.SRC), TG: sortRows(vals.TG) };
                const all = [...rows.SRC, ...rows.TG];
                return { key, ...ref, rows, named: all.filter(r => r.alias).length, total: all.length };
            })
            .sort((x, y) => x.alphaTag.localeCompare(y.alphaTag) || x.frequency - y.frequency);
    }, [candidates, aliases]);

    // Effective selection without setState-in-effect: fall back to the first channel.
    const selected = channels.find(c => c.key === selKey) ?? channels[0];

    const q = query.trim().toLowerCase();
    const results = useMemo(() => {
        if (!q) return [];
        return channels
            .map(c => {
                const channelMatch = c.alphaTag.toLowerCase().includes(q) || c.frequency.toFixed(4).includes(q);
                const match = (r: Row) => channelMatch
                    || String(r.value).includes(q)
                    || (r.alias?.name.toLowerCase().includes(q) ?? false);
                return { channel: c, rows: { SRC: c.rows.SRC.filter(match), TG: c.rows.TG.filter(match) } };
            })
            .filter(r => r.rows.SRC.length + r.rows.TG.length > 0);
    }, [channels, q]);

    const renderRows = (kind: Kind, rows: Row[], channel: ChannelEntry) => (
        <List dense disablePadding>
            {rows.map(row => (
                <AliasRow
                    key={`${channel.key}|${kind}|${row.value}`}
                    kind={kind}
                    row={row}
                    channel={channel}
                    onSave={onSave}
                    onDelete={onDelete}
                />
            ))}
        </List>
    );

    const renderChannelDetail = (c: ChannelEntry) => (
        <Box display="flex" flexDirection="column" gap={2}>
            {KINDS.map(kind => (
                <Box key={kind}>
                    <SectionHeader kind={kind} />
                    <AddAliasForm kind={kind} channel={c} onSave={onSave} />
                    {c.rows[kind].length === 0
                        ? <Typography variant="caption" color="text.secondary" sx={{ px: 2 }}>None seen in the last 7 days.</Typography>
                        : renderRows(kind, c.rows[kind], c)}
                </Box>
            ))}
            <Typography variant="caption" color="text.secondary">
                Names are saved per channel and appear in the log and live display. Clear a name or use the trash icon to remove it.
            </Typography>
        </Box>
    );

    const renderResults = () => {
        if (results.length === 0) {
            return <EmptyState icon={<SearchIcon />} title={`No aliases or IDs match “${query.trim()}”`} hint="Search by ID, name, channel tag or frequency." dense />;
        }
        return (
            <Box display="flex" flexDirection="column" gap={2.5}>
                {results.map(({ channel, rows }) => (
                    <Box key={channel.key}>
                        <Box display="flex" alignItems="center" gap={1} mb={1}>
                            <Typography variant="subtitle2" sx={{ fontWeight: 700, flexGrow: 1 }}>{channelLabel(channel)}</Typography>
                            <Button size="small" onClick={() => { setSelKey(channel.key); setQuery(''); }}>Go to channel</Button>
                        </Box>
                        {KINDS.filter(k => rows[k].length > 0).map(kind => (
                            <Box key={kind} mb={1}>
                                <SectionHeader kind={kind} />
                                {renderRows(kind, rows[kind], channel)}
                            </Box>
                        ))}
                    </Box>
                ))}
            </Box>
        );
    };

    const channelList = (
        <List dense disablePadding sx={{ width: 240, flexShrink: 0, borderRight: '1px solid', borderColor: 'divider', overflowY: 'auto', maxHeight: '60vh' }}>
            {channels.map(c => {
                const unnamed = c.total - c.named;
                return (
                    <ListItemButton key={c.key} selected={c.key === selected?.key} onClick={() => setSelKey(c.key)}>
                        <Box sx={{ minWidth: 0, flexGrow: 1 }}>
                            <Typography variant="body2" noWrap sx={{ fontWeight: 600 }}>{c.alphaTag || '(unnamed)'}</Typography>
                            <Typography variant="caption" color="text.secondary" sx={{ fontFamily: MONO }}>{c.frequency.toFixed(4)}</Typography>
                        </Box>
                        <Tooltip title={`${c.named} of ${c.total} IDs named`}>
                            <Box display="flex" alignItems="center" gap={0.5}>
                                {unnamed > 0 && <Box sx={{ width: 6, height: 6, borderRadius: '50%', bgcolor: 'warning.main' }} aria-label={`${unnamed} unnamed`} />}
                                <Typography variant="caption" color="text.secondary" sx={{ fontFamily: MONO }}>{c.named}/{c.total}</Typography>
                            </Box>
                        </Tooltip>
                    </ListItemButton>
                );
            })}
        </List>
    );

    const channelSelect = (
        <FormControl size="small" fullWidth sx={{ mb: 2 }}>
            <InputLabel id="alias-channel-label">Channel</InputLabel>
            <Select
                labelId="alias-channel-label"
                label="Channel"
                value={selected?.key ?? ''}
                onChange={e => setSelKey(e.target.value)}
            >
                {channels.map(c => (
                    <MenuItem key={c.key} value={c.key}>
                        {channelLabel(c)} ({c.named}/{c.total} named)
                    </MenuItem>
                ))}
            </Select>
        </FormControl>
    );

    return (
        <FormDialog
            open={open}
            onClose={onClose}
            title="Radio Aliases"
            icon={<BadgeIcon />}
            maxWidth="md"
            actions={
                <>
                    <Button startIcon={<FileDownloadIcon />} onClick={handleExport} disabled={aliases.length === 0}>Export</Button>
                    <Button startIcon={<FileUploadIcon />} onClick={() => fileInputRef.current?.click()}>Import</Button>
                    <Box flexGrow={1} />
                    <Button onClick={onClose} color="inherit">Close</Button>
                </>
            }
        >
            <input
                ref={fileInputRef}
                type="file"
                accept="application/json,.json"
                hidden
                onChange={handleImportFile}
            />
            {message && (
                <Alert severity="info" onClose={() => setMessage(null)} sx={{ mb: 2 }}>{message}</Alert>
            )}
            {channels.length === 0 ? (
                <EmptyState icon={<BadgeIcon />} title="No radio IDs seen yet" hint="SRC and TG values from the last 7 days will appear here to name." />
            ) : (
                <>
                    <TextField
                        size="small"
                        fullWidth
                        autoFocus
                        placeholder="Search IDs, names, channels…"
                        value={query}
                        onChange={e => setQuery(e.target.value)}
                        onKeyDown={e => { if (e.key === 'Escape' && query) { e.stopPropagation(); setQuery(''); } }}
                        sx={{ mb: 2 }}
                        slotProps={{
                            htmlInput: { 'aria-label': 'Search aliases' },
                            input: {
                                startAdornment: <InputAdornment position="start"><SearchIcon fontSize="small" /></InputAdornment>,
                                endAdornment: query ? (
                                    <InputAdornment position="end">
                                        <IconButton size="small" aria-label="Clear search" onClick={() => setQuery('')}>
                                            <ClearIcon fontSize="small" />
                                        </IconButton>
                                    </InputAdornment>
                                ) : undefined,
                            },
                        }}
                    />
                    {q ? renderResults() : wide ? (
                        <Box display="flex" gap={2}>
                            {channelList}
                            <Box sx={{ flexGrow: 1, minWidth: 0 }}>
                                <Typography variant="subtitle2" sx={{ fontWeight: 700, mb: 1.5 }}>{selected && channelLabel(selected)}</Typography>
                                {selected && renderChannelDetail(selected)}
                            </Box>
                        </Box>
                    ) : (
                        <>
                            {channelSelect}
                            {selected && renderChannelDetail(selected)}
                        </>
                    )}
                </>
            )}
        </FormDialog>
    );
};

// Memoized: the app re-renders on every scanner state update, which rarely changes these props.
export default memo(AliasManager);
