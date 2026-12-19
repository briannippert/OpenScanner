import { EditorMute } from './LiveMute';
import { useState } from 'react';
import { Alert, Button, Box, TextField, FormControl, FormHelperText, InputLabel, Select, MenuItem, Switch, FormControlLabel, FormGroup, Typography } from '@mui/material';
import SettingsInputAntennaIcon from '@mui/icons-material/SettingsInputAntenna';
import type { Channel, RadiosResponse } from '../../types';
import type { RadioPatch } from '../../hooks/useRadios';
import type { ScanGroup } from '../../hooks/useScanGroups';
import { isOnRadio } from '../../lib/receivers';
import { keyListError, keysForMode, keyTypesForMode } from '../../lib/channelKeys';
import { CTCSS_MAX, CTCSS_MIN, isFm, parseCtcss } from '../../lib/tones';
import ChannelKeysEditor from './ChannelKeysEditor';
import ReceptionPanel from './ReceptionPanel';
import Disclosure from '../common/Disclosure';
import FormDialog from '../common/FormDialog';

const FORM_ID = 'channel-form';

/** P25 decoding choices. A channel without one uses C4FM. */
const P25_DECODING = {
    auto: { label: 'Automatic', help: 'Checks the signal and picks C4FM or Simulcast. Start here. Experimental.' },
    c4fm: { label: 'C4FM', help: 'For systems with a single transmitter. Try Automatic if speech breaks up.' },
    lsm: { label: 'Simulcast (LSM / CQPSK)', help: 'For several transmitters on one frequency, when a strong signal still breaks up. Experimental.' },
};

const hexId = (digits: number, example: string) =>
    ({ pattern: `[0-9A-Fa-f]{1,${digits}}`, maxLength: digits, title: `Up to ${digits} hex digits, such as ${example}` });

interface Props {
    channel: Channel;
    groups: ScanGroup[];
    bothReceivers: boolean;
    fromRadio?: string;
    /** The SDRs and what they carry, for the live readings. */
    radios: RadiosResponse | null;
    radioError?: string | null;
    onUpdateRadio: (id: string, patch: RadioPatch) => void | Promise<boolean>;
    /** Resolves false when the save failed; the editor then stays open with what was typed. */
    onSave: (channel: Channel) => void | boolean | Promise<void | boolean>;
    onClose: () => void;
}

const Group = ({ title, children }: { title: string; children: React.ReactNode }) => (
    <Box role="group" aria-label={title} display="flex" flexDirection="column" gap={2}>
        <Typography variant="subtitle2" sx={{ fontWeight: 700, letterSpacing: 0.5, textTransform: 'uppercase', color: 'text.secondary' }}>{title}</Typography>
        {children}
    </Box>
);

export default function ChannelEditor({
    channel, groups, bothReceivers, fromRadio, radios, radioError, onUpdateRadio, onSave, onClose,
}: Props) {
    const [editing, setEditing] = useState(channel);
    // One tone field stands for two settings: `tone`, which is only a label, and `ctcssHz`, which
    // the receiver requires. Neither is touched until the user changes the tone here, so a label
    // such as "136.5 PL" survives an unrelated edit.
    const [tone, setTone] = useState({
        text: channel.ctcssHz != null ? String(channel.ctcssHz) : channel.tone ?? '',
        required: channel.ctcssHz != null,
        changed: false,
    });
    const wasOnRadio = !!channel.id && isOnRadio(channel);
    // The radio's limits, and what is said about it, only concern its own channels.
    const onRadio = bothReceivers && !isOnRadio(editing) ? undefined : fromRadio;

    const fm = isFm(editing.mode);
    const hz = parseCtcss(tone.text);
    const canRequireTone = !onRadio && fm;
    const requireTone = canRequireTone && tone.required && tone.text.trim() !== '';
    const toneError = tone.changed && requireTone && hz == null;
    const toneIsNac = editing.mode === 'P25';

    /** The channel as it would be saved. */
    const result = (): Channel => {
        const saved = { ...editing };
        if (tone.changed || !canRequireTone) saved.tone = tone.text.trim();
        if (!canRequireTone) delete saved.ctcssHz;
        else if (tone.changed) saved.ctcssHz = requireTone ? hz : null;
        return saved;
    };
    const draft = result();
    // Entries for another mode stay in the form while modes are being tried out, but aren't saved.
    const keys = keysForMode(editing.encryptionKeys, editing.mode);

    const handleFormSave = async (e: React.FormEvent) => {
        e.preventDefault();
        if (keyListError(keys) || toneError) return;
        const saved = { ...draft, encryptionKeys: keys };
        if (!channel.id && (editing.mode !== 'P25' || onRadio)) delete saved.p25Demodulation;
        if (await onSave(saved) !== false) onClose();
    };

    const handleChange = (field: keyof Channel, value: string | number | boolean) => {
        const coerced = value === '' ? undefined : value;
        setEditing({ ...editing, [field]: coerced });
    };

    const applyFix = (patch: Partial<Channel>) => {
        if (patch.ctcssHz !== undefined) setTone({ ...tone, required: patch.ctcssHz != null, changed: true });
        else setEditing({ ...editing, ...patch });
    };

    const decoding = editing.p25Demodulation ?? 'c4fm';
    const phase2 = !onRadio && editing.mode === 'P25' && editing.p25Phase === 2;
    const trunking = !onRadio && editing.mode === 'P25' && !!editing.p25Trunking;
    // The voice is unscrambled with all three IDs or none.
    const hasSystemIds = phase2 && !trunking && !!(editing.p25Wacn || editing.p25SystemId);
    const decodingHelp = !phase2 ? P25_DECODING[decoding].help
        : decoding === 'auto' ? 'Checks the signal and picks FM or Simulcast. Start here.'
            : decoding === 'c4fm' ? 'Try it if Automatic breaks up on a strong signal.' : P25_DECODING.lsm.help;
    const measured = !!channel.id && !onRadio && !wasOnRadio;
    const details = [[editing.city, editing.state].filter(Boolean).join(', '), editing.tag, editing.license, editing.description]
        .filter(Boolean).join(' · ');
    const advanced = [editing.highPriority && 'High priority', keys.length > 0 && `${keys.length} encryption key${keys.length === 1 ? '' : 's'}`]
        .filter(Boolean).join(' · ');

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
            <Box component="form" id={FORM_ID} onSubmit={handleFormSave} display="flex" flexDirection="column" gap={3} mt={1}>
                <Group title="Basics">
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
                    <Box display="flex" gap={2}>
                        <FormControl sx={{ flex: 1 }}>
                            <InputLabel>Mode</InputLabel>
                            <Select value={editing.mode} label="Mode" onChange={e => {
                                // On the radio the tone field also holds a P25 NAC, which means nothing in another mode.
                                const sameKind = [e.target.value, editing.mode].every(m => m === 'NFM' || m === 'FM');
                                setEditing({ ...editing, mode: e.target.value, bandwidth: sameKind ? editing.bandwidth : null });
                                if (onRadio && !sameKind) setTone({ text: '', required: false, changed: true });
                            }}>
                                <MenuItem value="P25">P25 (Digital)</MenuItem>
                                <MenuItem value="DMR">DMR (Digital)</MenuItem>
                                <MenuItem value="NFM">NFM (Analog)</MenuItem>
                                {!['P25', 'DMR', 'NFM'].includes(editing.mode) && <MenuItem value={editing.mode}>{editing.mode}</MenuItem>}
                            </Select>
                        </FormControl>
                        {!(onRadio && !toneIsNac && !fm) && <TextField
                            label={toneIsNac ? 'NAC' : 'Tone'}
                            value={tone.text}
                            onChange={e => setTone({ ...tone, text: e.target.value, changed: true })}
                            error={toneError}
                            helperText={toneError ? `Enter a CTCSS tone from ${CTCSS_MIN} to ${CTCSS_MAX} Hz.`
                                : hasSystemIds ? 'Used with the WACN and system ID.'
                                    : !onRadio && !fm ? 'A note only. It does not filter calls.' : undefined}
                            required={hasSystemIds}
                            slotProps={hasSystemIds ? { htmlInput: hexId(3, '293') } : undefined}
                            sx={{ flex: 1 }}
                            placeholder={!toneIsNac ? 'e.g. 100.0' : onRadio ? 'e.g. 293, empty for any' : 'e.g. 293'}
                        />}
                    </Box>
                    {canRequireTone && tone.text.trim() !== '' && (
                        <FormControl>
                            <FormControlLabel label="Only open for this tone"
                                control={<Switch checked={requireTone} disabled={hz == null && !requireTone}
                                    onChange={(_, required) => setTone({ ...tone, required, changed: true })} />} />
                            <FormHelperText sx={{ mx: 0 }}>
                                {requireTone
                                    ? 'Anything without the tone is ignored: no audio, recordings or alerts. If the channel goes silent, the tone is wrong.'
                                    : hz != null
                                        ? 'The tone is only a note for now. Static and other agencies on this frequency can open the channel.'
                                        : 'A note only. The receiver can require CTCSS tones such as 136.5, but not DCS codes.'}
                            </FormHelperText>
                        </FormControl>
                    )}
                    <TextField select label="Scan group" value={editing.groupId ?? ''}
                        onChange={e => setEditing({ ...editing, groupId: e.target.value === '' ? null : Number(e.target.value) })}>
                        <MenuItem value="">Ungrouped</MenuItem>
                        {groups.map(g => <MenuItem key={g.id} value={g.id}>{g.name}</MenuItem>)}
                    </TextField>
                    <FormGroup>
                        <EditorMute channel={editing} set={muted => setEditing({ ...editing, muted })} />
                        <FormControlLabel
                            control={<Switch checked={editing.avoid} onChange={e => handleChange('avoid', e.target.checked)} />}
                            label="Avoid Channel"
                        />
                    </FormGroup>
                </Group>
                {(!onRadio || fm || editing.mode === 'DMR') && <Group title="Reception">
                    {fm && (
                        <TextField select label="Bandwidth" value={editing.bandwidth ?? ''}
                            onChange={e => handleChange('bandwidth', e.target.value)}
                            slotProps={{ select: { displayEmpty: true }, inputLabel: { shrink: true } }}
                            helperText="If voices sound distorted, try the other width.">
                            <MenuItem value="">Default ({editing.mode === 'FM' ? 'wide' : 'narrow'})</MenuItem>
                            <MenuItem value="narrow">Narrow: 12.5 kHz (most systems since 2013)</MenuItem>
                            <MenuItem value="wide">Wide: 25 kHz</MenuItem>
                        </TextField>
                    )}
                    {!onRadio && editing.mode === 'P25' && (
                        <TextField select label="P25 phase" fullWidth value={phase2 ? '2' : '1'}
                            onChange={e => setEditing({ ...editing, p25Phase: e.target.value === '2' ? 2 : null })}
                            helperText={trunking ? 'The phase of the control channel. It is usually Phase 1, even when the calls are Phase 2.'
                                : phase2 ? 'Experimental. Not yet tested on real Phase 2 voice.' : undefined}>
                            <MenuItem value="1">Phase 1</MenuItem>
                            <MenuItem value="2">Phase 2 (TDMA)</MenuItem>
                        </TextField>
                    )}
                    {!onRadio && editing.mode === 'P25' && (
                        <FormControl>
                            <FormControlLabel label="Trunked system"
                                control={<Switch checked={trunking}
                                    onChange={(_, on) => setEditing({ ...editing, p25Trunking: on })} />} />
                            <FormHelperText sx={{ mx: 0 }}>
                                {trunking
                                    ? 'Experimental. The frequency above must be the control channel. Its SDR stays within 2.4 MHz of it, and calls outside that are missed.'
                                    : 'Turn on for a control channel, to follow its calls to other frequencies.'}
                            </FormHelperText>
                        </FormControl>
                    )}
                    {trunking && (
                        <TextField label="Talkgroups" value={editing.p25Talkgroups ?? ''} fullWidth placeholder="All"
                            slotProps={{ htmlInput: { pattern: '[0-9]+([ ,;]+[0-9]+)*[ ,;]*', title: 'Numbers separated by commas, such as 1201, 1305' }, inputLabel: { shrink: true } }}
                            helperText="Numbers separated by commas. Leave it empty to follow every call that isn't encrypted."
                            onChange={e => setEditing({ ...editing, p25Talkgroups: e.target.value || null })} />
                    )}
                    {phase2 && !trunking && <>
                        <Box display="flex" gap={2}>
                            <TextField select label="Slot" value={editing.p25Slot?.toString() ?? ''} sx={{ flex: 1 }}
                                onChange={e => setEditing({ ...editing, p25Slot: e.target.value === '' ? null : Number(e.target.value) })}
                                slotProps={{ select: { displayEmpty: true }, inputLabel: { shrink: true } }}>
                                <MenuItem value="">Both</MenuItem>
                                <MenuItem value="1">Slot 1</MenuItem>
                                <MenuItem value="2">Slot 2</MenuItem>
                            </TextField>
                            <TextField label="WACN" value={editing.p25Wacn ?? ''} sx={{ flex: 1 }} placeholder="e.g. BEE00"
                                required={hasSystemIds} slotProps={{ htmlInput: hexId(5, 'BEE00') }}
                                onChange={e => setEditing({ ...editing, p25Wacn: e.target.value.trim() || null })} />
                            <TextField label="System ID" value={editing.p25SystemId ?? ''} sx={{ flex: 1 }} placeholder="e.g. 2D1"
                                required={hasSystemIds} slotProps={{ htmlInput: hexId(3, '2D1') }}
                                onChange={e => setEditing({ ...editing, p25SystemId: e.target.value.trim() || null })} />
                        </Box>
                        <FormHelperText sx={{ mx: 0, mt: -1 }}>
                            Phase 2 voice is scrambled with the WACN, system ID and NAC. Enter all three, or you may hear nothing.
                            RadioReference lists them for most systems.
                        </FormHelperText>
                    </>}
                    {!onRadio && editing.mode === 'P25' && (
                        <TextField select label="P25 decoding" fullWidth value={decoding}
                            onChange={e => setEditing({ ...editing, p25Demodulation:
                                e.target.value === 'c4fm' ? null : e.target.value as 'auto' | 'lsm' })}
                            helperText={decodingHelp}>
                            {Object.entries(P25_DECODING).map(([value, { label }]) => <MenuItem key={value} value={value}>{phase2 && value === 'c4fm' ? 'FM' : label}</MenuItem>)}
                        </TextField>
                    )}
                    {!onRadio && editing.mode === 'P25' && !phase2 && (
                        <TextField select label="P25 filter" fullWidth
                            value={editing.bandwidth === 'p25-narrow' ? 'p25-narrow' : 'standard'}
                            onChange={e => setEditing({ ...editing, bandwidth: e.target.value === 'p25-narrow' ? 'p25-narrow' : null })}
                            helperText="Narrow keeps out more noise. Try it if speech breaks up, and go back if you miss calls.">
                            <MenuItem value="standard">Standard</MenuItem>
                            <MenuItem value="p25-narrow">Narrow</MenuItem>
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
                    {radioError && <Alert severity="error">{radioError}</Alert>}
                    {measured
                        ? <ReceptionPanel channel={draft} saved={channel} radios={radios} onChangeChannel={applyFix} onUpdateRadio={onUpdateRadio} />
                        : !onRadio && <Typography variant="body2" color="text.secondary">Save the channel to see how well it is received.</Typography>}
                </Group>}
                <Disclosure title="Details" summary={details}>
                    <TextField label="Description" value={editing.description} onChange={e => handleChange('description', e.target.value)} />
                    <Box display="flex" gap={2}>
                        <TextField
                            label="City"
                            value={editing.city ?? ''}
                            onChange={e => handleChange('city', e.target.value)}
                            sx={{ flex: 2 }}
                            helperText="Helps AI find addresses when a call doesn't name the town"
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
                </Disclosure>
                {!onRadio && <Disclosure title="Advanced" summary={advanced} invalid={!!keyListError(keys)}>
                    <FormControlLabel
                        control={<Switch checked={!!editing.highPriority} onChange={e => handleChange('highPriority', e.target.checked)} />}
                        label="High priority (prefer continuous wideband scanning)"
                    />
                    {keyTypesForMode(editing.mode).length > 0 && (
                        <ChannelKeysEditor
                            mode={editing.mode}
                            keys={keys}
                            onChange={encryptionKeys => setEditing({ ...editing, encryptionKeys })}
                        />
                    )}
                </Disclosure>}
            </Box>
        </FormDialog>
    );
}
