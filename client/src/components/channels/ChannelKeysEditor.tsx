import React from 'react';
import { Box, Button, FormControl, IconButton, InputLabel, MenuItem, Select, TextField, Typography } from '@mui/material';
import AddIcon from '@mui/icons-material/Add';
import DeleteIcon from '@mui/icons-material/Delete';
import type { ChannelKey, ChannelKeyType } from '../../types';
import { KEY_TYPES, keyListError, keyTypesForMode } from '../../lib/channelKeys';

interface Props {
    mode: string;
    keys: ChannelKey[];
    onChange: (keys: ChannelKey[]) => void;
}

const BASIC_PATTERN = '[1-9]|[1-9][0-9]|1[0-9][0-9]|2[0-4][0-9]|25[0-5]';

/**
 * The decryption keys on a digital channel. The server never sends a saved key back, so a saved
 * entry has an empty key field; leaving it empty keeps the key.
 */
const ChannelKeysEditor: React.FC<Props> = ({ mode, keys, onChange }) => {
    const types = keyTypesForMode(mode);
    const dmr = mode === 'DMR';
    const error = keyListError(keys);
    const hasBasic = keys.some(k => k.type === 'basic');

    const update = (index: number, change: Partial<ChannelKey>) =>
        onChange(keys.map((k, i) => (i === index ? { ...k, ...change } : k)));

    return (
        <Box role="group" aria-label="Encryption keys" display="flex" flexDirection="column" gap={1.5}>
            <Box>
                <Typography variant="subtitle2">Encryption keys</Typography>
                <Typography variant="body2" color="text.secondary">
                    Optional. For systems you are authorized to monitor. An encrypted call plays when its type and key ID match an entry.
                </Typography>
            </Box>
            {keys.map((k, i) => {
                const basic = k.type === 'basic';
                const { digits } = KEY_TYPES[k.type];
                return (
                    <Box key={i} display="flex" gap={1} alignItems="flex-start" flexWrap={{ xs: 'wrap', sm: 'nowrap' }}>
                        <FormControl size="small" sx={{ minWidth: 150 }}>
                            <InputLabel id={`key-type-${i}`}>Type</InputLabel>
                            <Select
                                labelId={`key-type-${i}`}
                                label="Type"
                                value={k.type}
                                // A saved key belongs to its type and ID, so changing either needs the key again.
                                onChange={e => update(i, {
                                    type: e.target.value as ChannelKeyType, key: undefined, hasKey: false,
                                    ...(e.target.value === 'basic' ? { keyId: 0 } : basic ? { keyId: undefined } : {}),
                                })}
                            >
                                {types.map(t => (
                                    <MenuItem key={t} value={t} disabled={t === 'basic' && keys.length > 1}>{KEY_TYPES[t].label}</MenuItem>
                                ))}
                            </Select>
                        </FormControl>
                        {!basic && (
                            <TextField
                                size="small"
                                label="Key ID (hex)"
                                required
                                value={k.keyId?.toString(16).toUpperCase() ?? ''}
                                onChange={e => {
                                    const hex = e.target.value.replace(/[^0-9a-f]/gi, '').slice(dmr ? -2 : -4);
                                    update(i, { keyId: hex === '' ? undefined : parseInt(hex, 16), hasKey: false });
                                }}
                                inputProps={dmr ? { pattern: '0*[1-9A-F][0-9A-F]*', title: '1 to FF' } : undefined}
                                sx={{ width: 150, flexShrink: 0 }}
                            />
                        )}
                        <TextField
                            size="small"
                            type="password"
                            label={basic ? 'Key number (1–255)' : 'Key'}
                            required={!k.hasKey}
                            value={k.key ?? ''}
                            onChange={e => update(i, { key: e.target.value.replace(/\s/g, '') || undefined })}
                            placeholder={k.hasKey ? 'Saved, type to replace' : undefined}
                            helperText={basic ? undefined : `${digits} hex digits${k.key ? `, ${k.key.length} entered` : ''}`}
                            slotProps={{ inputLabel: k.hasKey ? { shrink: true } : undefined }}
                            inputProps={{
                                autoComplete: 'new-password',
                                pattern: basic ? BASIC_PATTERN : `[0-9A-Fa-f]{${digits}}`,
                                title: basic ? 'A number from 1 to 255' : `${digits} hex digits`,
                            }}
                            sx={{ flex: 1, minWidth: 160 }}
                        />
                        <IconButton aria-label={`Remove key ${i + 1}`} onClick={() => onChange(keys.filter((_, j) => j !== i))}>
                            <DeleteIcon />
                        </IconButton>
                    </Box>
                );
            })}
            {error && <Typography role="alert" color="error" variant="body2">{error}</Typography>}
            <Button
                size="small"
                startIcon={<AddIcon />}
                disabled={hasBasic}
                onClick={() => onChange([...keys, { type: 'aes256' }])}
                sx={{ alignSelf: 'flex-start' }}
            >
                Add key
            </Button>
        </Box>
    );
};

export default ChannelKeysEditor;
