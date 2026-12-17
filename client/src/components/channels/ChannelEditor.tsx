import { EditorMute } from './LiveMute';
import { useState } from 'react';
import { Button, Box, TextField, FormControl, InputLabel, Select, MenuItem, Switch, FormControlLabel, FormGroup } from '@mui/material';
import SettingsInputAntennaIcon from '@mui/icons-material/SettingsInputAntenna';
import type { Channel } from '../../types';
import type { ScanGroup } from '../../hooks/useScanGroups';
import { isOnRadio } from '../../lib/receivers';
import { keyListError, keysForMode, keyTypesForMode } from '../../lib/channelKeys';
import ChannelKeysEditor from './ChannelKeysEditor';
import FormDialog from '../common/FormDialog';

const FORM_ID = 'channel-form';

interface Props {
    channel: Channel;
    groups: ScanGroup[];
    bothReceivers: boolean;
    fromRadio?: string;
    /** Resolves false when the save failed; the editor then stays open with what was typed. */
    onSave: (channel: Channel) => void | boolean | Promise<void | boolean>;
    onClose: () => void;
}

export default function ChannelEditor({ channel, groups, bothReceivers, fromRadio, onSave, onClose }: Props) {
    const [editing, setEditing] = useState(channel);
    const wasOnRadio = !!channel.id && isOnRadio(channel);
    const handleFormSave = async (e: React.FormEvent) => {
        e.preventDefault();
        // Entries for another mode stay in the form while modes are being tried out, but aren't saved.
        const keys = keysForMode(editing.encryptionKeys, editing.mode);
        if (keyListError(keys)) return;
        const saved = { ...editing, encryptionKeys: keys };
        if (!channel.id && (editing.mode !== 'P25' || onRadio)) delete saved.p25Demodulation;
        if (onRadio || !['NFM', 'FM'].includes(editing.mode)) delete saved.ctcssHz;
        if (await onSave(saved) !== false) onClose();
    };

    const handleChange = (field: keyof Channel, value: string | number | boolean) => {
        const coerced = value === '' ? undefined : value;
        setEditing({ ...editing, [field]: coerced });
    };

    // The radio's limits, and what is said about it, only concern its own channels.
    const onRadio = bothReceivers && !isOnRadio(editing) ? undefined : fromRadio;

    return (
        <FormDialog
            open
            onClose={onClose}
            title={editing.id ? 'Edit Channel' : 'Add Channel'}
            icon={<SettingsInputAntennaIcon />}
            actions={
                <>
                    <Button onClick={onClose} color="inherit">Cancel</Button>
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
                            setEditing({ ...editing, mode: e.target.value, bandwidth: sameKind ? editing.bandwidth : null, ...(onRadio && !sameKind ? { tone: '' } : {}) });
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
                {!onRadio && (editing.mode === 'NFM' || editing.mode === 'FM') && (
                    <TextField label="CTCSS receive squelch (Hz)" type="number"
                        inputProps={{ min: 60, max: 260, step: 0.1 }}
                        value={editing.ctcssHz ?? ''}
                        onChange={e => handleChange('ctcssHz', e.target.value === '' ? '' : Number(e.target.value))}
                        helperText="Leave blank to hear all traffic. A value requires that tone for audio, recording and alerts." />
                )}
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
                {!onRadio && editing.mode === 'P25' && (
                    <TextField select label="P25 demodulation" fullWidth
                        value={editing.p25Demodulation ?? 'c4fm'}
                        onChange={e => setEditing({ ...editing, p25Demodulation:
                            e.target.value === 'c4fm' ? null : e.target.value as 'auto' | 'lsm' })}
                        helperText="Try simulcast for broken audio on a strong signal. Auto and simulcast are experimental.">
                        <MenuItem value="c4fm">C4FM</MenuItem>
                        <MenuItem value="auto">Auto (default)</MenuItem>
                        <MenuItem value="lsm">Simulcast (LSM / CQPSK)</MenuItem>
                    </TextField>
                )}
                {!onRadio && editing.mode === 'P25' && (
                    <TextField select label="P25 filter" fullWidth
                        value={editing.bandwidth === 'p25-narrow' ? 'p25-narrow' : 'standard'}
                        onChange={e => setEditing({ ...editing, bandwidth: e.target.value === 'p25-narrow' ? 'p25-narrow' : null })}
                        helperText="Try Narrow if speech breaks up. Return to Standard if you miss calls.">
                        <MenuItem value="standard">Standard (6.25 kHz cutoff)</MenuItem>
                        <MenuItem value="p25-narrow">Narrow (3 kHz cutoff)</MenuItem>
                    </TextField>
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
                    <EditorMute channel={editing} set={muted => setEditing({ ...editing, muted })} />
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
