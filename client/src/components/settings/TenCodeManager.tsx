import React, { memo, useEffect, useMemo, useState } from 'react';
import {
    Box, Button, FormControl, IconButton, InputAdornment, InputLabel, List, ListItem, MenuItem, Select, TextField, Tooltip, Typography,
} from '@mui/material';
import AddIcon from '@mui/icons-material/Add';
import ClearIcon from '@mui/icons-material/Clear';
import DeleteOutlineIcon from '@mui/icons-material/DeleteOutline';
import RestoreIcon from '@mui/icons-material/Restore';
import SearchIcon from '@mui/icons-material/Search';
import TagIcon from '@mui/icons-material/Tag';
import VisibilityOffIcon from '@mui/icons-material/VisibilityOff';
import type { TenCodeOverride } from '../../types';
import { COMMON, US_STATES, normalizeCode, tenCodeRows, type OverrideIndex, type TenCodeRow } from '../../lib/tenCodes';
import FormDialog from '../common/FormDialog';
import EmptyState from '../common/EmptyState';

interface Props {
    open: boolean;
    onClose: () => void;
    overrides: OverrideIndex;
    /** The state shown first; the common list when there is none. */
    defaultState?: string;
    onSave: (entry: TenCodeOverride) => Promise<boolean>;
    onReset: (state: string, code: string) => Promise<boolean>;
    /** Called when the dialog opens, to pick up changes made in another browser. */
    onOpened: () => void;
}

const MONO = '"Roboto Mono", ui-monospace, SFMono-Regular, Menlo, monospace';
const MAX_MEANING = 200;

/** One code: its meaning saves on blur or Enter. */
const CodeRow: React.FC<{
    state: string;
    row: TenCodeRow;
    onSave: Props['onSave'];
    onReset: Props['onReset'];
}> = ({ state, row, onSave, onReset }) => {
    const { code, meaning, hidden, changed, hasDefault } = row;
    // null = not editing; show the saved meaning.
    const [draft, setDraft] = useState<string | null>(null);

    const commit = async () => {
        const next = draft?.trim();
        if (next && next !== meaning && !await onSave({ state, code, meaning: next, hidden: false })) return; // keep what was typed
        setDraft(null);
    };

    const action = changed
        ? hasDefault
            ? { label: 'Reset to default', icon: <RestoreIcon fontSize="small" />, run: () => onReset(state, code) }
            : { label: 'Delete', icon: <DeleteOutlineIcon fontSize="small" />, run: () => onReset(state, code) }
        : { label: 'Hide', icon: <VisibilityOffIcon fontSize="small" />, run: () => onSave({ state, code, meaning: '', hidden: true }) };

    return (
        <ListItem divider sx={{ gap: 1, pr: 1 }} data-testid={`ten-code-${code}`}>
            <Typography sx={{ minWidth: 72, fontFamily: MONO, fontWeight: 700, color: hidden ? 'text.disabled' : 'text.primary' }}>
                10-{code}
            </Typography>
            <TextField
                size="small"
                fullWidth
                placeholder={hidden ? 'Hidden. Type a meaning to show it again.' : undefined}
                value={draft ?? meaning}
                onChange={e => setDraft(e.target.value)}
                onBlur={() => void commit()}
                onKeyDown={e => {
                    if (e.key === 'Enter') (e.target as HTMLInputElement).blur();
                    if (e.key === 'Escape' && draft !== null) { e.stopPropagation(); setDraft(null); }
                }}
                slotProps={{
                    htmlInput: { 'aria-label': `Meaning of 10-${code}`, maxLength: MAX_MEANING },
                    input: { sx: changed ? { fontWeight: 600 } : undefined },
                }}
            />
            <Tooltip title={action.label}>
                <IconButton size="small" aria-label={`${action.label}: 10-${code}`} onClick={() => { setDraft(null); void action.run(); }}>
                    {action.icon}
                </IconButton>
            </Tooltip>
        </ListItem>
    );
};

const AddCodeForm: React.FC<{ state: string; onSave: Props['onSave'] }> = ({ state, onSave }) => {
    const [code, setCode] = useState('');
    const [meaning, setMeaning] = useState('');
    const normalized = normalizeCode(code);

    const submit = async (e: React.FormEvent) => {
        e.preventDefault();
        if (!normalized || !meaning.trim()) return;
        if (!await onSave({ state, code: normalized, meaning: meaning.trim(), hidden: false })) return;
        setCode('');
        setMeaning('');
    };

    return (
        <Box component="form" onSubmit={submit} sx={{ display: 'flex', gap: 1, alignItems: 'center', px: 2, pb: 1.5 }}>
            <TextField
                size="small"
                placeholder="10-100"
                value={code}
                onChange={e => setCode(e.target.value)}
                error={!!code.trim() && !normalized}
                sx={{ width: 104, flexShrink: 0 }}
                slotProps={{ htmlInput: { 'aria-label': 'New code', style: { fontFamily: MONO } } }}
            />
            <TextField
                size="small"
                fullWidth
                placeholder="Meaning"
                value={meaning}
                onChange={e => setMeaning(e.target.value)}
                slotProps={{ htmlInput: { 'aria-label': 'New meaning', maxLength: MAX_MEANING } }}
            />
            <Button type="submit" variant="outlined" size="small" startIcon={<AddIcon />} disabled={!normalized || !meaning.trim()} sx={{ flexShrink: 0 }}>
                Add
            </Button>
        </Box>
    );
};

const TenCodeManager: React.FC<Props> = ({ open, onClose, overrides, defaultState, onSave, onReset, onOpened }) => {
    const [picked, setPicked] = useState<string | null>(null);
    const [query, setQuery] = useState('');
    const state = picked ?? defaultState ?? COMMON;

    useEffect(() => { if (open) onOpened(); }, [open, onOpened]);

    const rows = useMemo(() => tenCodeRows(state, overrides), [state, overrides]);
    const q = query.trim().toLowerCase();
    const shown = q ? rows.filter(r => `10-${r.code}`.toLowerCase().includes(q) || r.meaning.toLowerCase().includes(q)) : rows;

    return (
        <FormDialog open={open} onClose={onClose} title="10-Codes" icon={<TagIcon />} actions={<Button onClick={onClose} color="inherit">Close</Button>}>
            <Typography variant="body2" color="text.secondary" sx={{ mb: 2 }}>
                Meanings shown when you point at a 10-code in a transcript. The lists are a best guess and agencies differ, so change
                what doesn't match yours. Changes apply to everyone using this scanner.
            </Typography>
            <Box sx={{ display: 'flex', flexWrap: 'wrap', gap: 1.5, mb: 2 }}>
                <FormControl size="small" sx={{ flex: '1 1 180px' }}>
                    <InputLabel id="ten-code-state-label">State</InputLabel>
                    <Select labelId="ten-code-state-label" label="State" value={state} onChange={e => setPicked(e.target.value)}>
                        <MenuItem value={COMMON}>Common (all states)</MenuItem>
                        {Object.entries(US_STATES).map(([code, name]) => <MenuItem key={code} value={code}>{name}</MenuItem>)}
                    </Select>
                </FormControl>
                <TextField
                    size="small"
                    placeholder="Search codes or meanings…"
                    value={query}
                    onChange={e => setQuery(e.target.value)}
                    onKeyDown={e => { if (e.key === 'Escape' && query) { e.stopPropagation(); setQuery(''); } }}
                    sx={{ flex: '2 1 220px' }}
                    slotProps={{
                        htmlInput: { 'aria-label': 'Search 10-codes' },
                        input: {
                            startAdornment: <InputAdornment position="start"><SearchIcon fontSize="small" /></InputAdornment>,
                            endAdornment: query ? (
                                <InputAdornment position="end">
                                    <IconButton size="small" aria-label="Clear search" onClick={() => setQuery('')}><ClearIcon fontSize="small" /></IconButton>
                                </InputAdornment>
                            ) : undefined,
                        },
                    }}
                />
            </Box>
            <AddCodeForm key={state} state={state} onSave={onSave} />
            {shown.length === 0
                ? <EmptyState icon={<SearchIcon />} title={`No codes match “${query.trim()}”`} dense />
                : (
                    <List dense disablePadding>
                        {shown.map(row => <CodeRow key={`${state}|${row.code}`} state={state} row={row} onSave={onSave} onReset={onReset} />)}
                    </List>
                )}
        </FormDialog>
    );
};

// Memoized: the app re-renders on every scanner state update, which rarely changes these props.
export default memo(TenCodeManager);
