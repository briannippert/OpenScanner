import { useContext, useState } from 'react';
import { Alert, Box, Button, Typography } from '@mui/material';
import GraphicEqIcon from '@mui/icons-material/GraphicEq';
import StatusChip from '../common/StatusChip';
import { LiveStateContext } from '../common/LiveStateContext';
import type { RadioPatch } from '../../hooks/useRadios';
import { diagnose, diagnoseSilence, liveReception, p25FailureRate, rateReception, type Finding } from '../../lib/reception';
import { gainName, type GainKey } from '../../lib/radios';
import type { Channel, ParallelChannelState, RadiosResponse } from '../../types';
import { MuteContext } from './MuteContext';
import { PlayerContext } from './PlayerContext';
import LastCall from './LastCall';

interface Props {
    /** The channel as edited so far. */
    channel: Channel;
    /** The channel as the scanner has it. */
    saved: Channel;
    radios: RadiosResponse | null;
    onChangeChannel: (patch: Partial<Channel>) => void;
    onUpdateRadio: (id: string, patch: RadioPatch) => void | Promise<boolean>;
}

/** A gain set from here, with the readings from before it. */
interface GainChange {
    radio: string;
    key: GainKey;
    from: number;
    to: number;
    before: string;
}

/** The last gain change made for each channel. Kept outside the panel, which closes while the user listens. */
const gainChanges = new Map<number, GainChange>();

const TONE = { Good: 'success', Fair: 'warn', Poor: 'error' } as const;

const measured = (live?: ParallelChannelState) => {
    const failed = p25FailureRate(live?.quality);
    return [
        live?.snrDb != null && `recent calls ${live.snrDb.toFixed(0)} dB above noise`,
        failed != null && `${Math.round(failed * 100)}% of P25 checks failed`,
    ].filter(Boolean);
};

/** How a channel is being received right now, and a check for why it sounds bad or is silent. */
export default function ReceptionPanel({ channel, saved, radios, onChangeChannel, onUpdateRadio }: Props) {
    const state = useContext(LiveStateContext);
    const mutes = useContext(MuteContext);
    const player = useContext(PlayerContext);
    const [checking, setChecking] = useState(false);
    const [change, setChange] = useState(() => gainChanges.get(saved.id!));
    const { live, sdr, radio } = liveReception(saved, state, radios);
    const heard = live?.snrDb != null || !!live?.quality?.checks;
    const rating = rateReception(live);
    const trunk = live?.trunk;

    const name = (radio ?? sdr)?.label;
    const readings = live ? [
        name && `On ${name}`,
        live.currentSignalDb != null && `signal now ${live.currentSignalDb.toFixed(0)} dB`,
        trunk ? (trunk.isReceiving ? 'control channel heard' : 'no control channel heard') : !heard && 'no calls measured yet',
        trunk && `${trunk.followed} call${trunk.followed === 1 ? '' : 's'} followed`,
        ...measured(live),
    ].filter(Boolean).join(' · ') : 'No live readings. They appear while an SDR fast-scans this channel.';

    return (
        <Box sx={{ display: 'flex', flexDirection: 'column', gap: 1 }}>
            <Box sx={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: 1.5, flexWrap: 'wrap' }}>
                {rating && <StatusChip label={`${rating} reception`} tone={TONE[rating]} />}
                <Typography variant="body2" color="text.secondary" data-testid="reception" sx={{ flex: '1 1 220px' }}>{readings}</Typography>
                <Button size="small" variant="outlined" startIcon={<GraphicEqIcon />} aria-expanded={checking}
                    onClick={() => setChecking(!checking)}>
                    Check the sound
                </Button>
            </Box>
            {checking && <>
                {gainChange()}
                {findings()}
                <LastCall channel={saved} />
            </>}
        </Box>
    );

    /** What to compare the readings with after a gain change, and the way back. */
    function gainChange() {
        const changed = change && radios?.devices.find(d => d.id === change.radio);
        // Changed again somewhere else, so the comparison no longer holds.
        if (!change || !changed || changed[change.key] !== change.to) return null;
        return (
            <Alert severity="info" sx={{ '& .MuiAlert-message': { flex: 1 } }}>
                <Typography variant="body2" fontWeight={700}>
                    {changed.label} gain changed from {gainName(change.from)} to {gainName(change.to)}
                </Typography>
                <Typography variant="body2">
                    {change.before ? `Before: ${change.before}. ` : ''}Listen to a few calls, then compare with the readings above.
                </Typography>
                <Button size="small" variant="outlined" color="inherit" sx={{ mt: 1 }}
                    onClick={async () => {
                        if (await onUpdateRadio(change.radio, { [change.key]: change.from }) !== false) remember(undefined);
                    }}>
                    Put the gain back to {gainName(change.from)}
                </Button>
            </Alert>
        );
    }

    function remember(next?: GainChange) {
        if (next) gainChanges.set(saved.id!, next);
        else gainChanges.delete(saved.id!);
        setChange(next);
    }

    async function apply(fix: NonNullable<Finding['fix']>) {
        if ('channel' in fix) onChangeChannel(fix.channel);
        else if ('unmute' in fix) mutes.changeMute(fix.unmute);
        else if ('action' in fix) player?.act(fix.action);
        else {
            const { id, patch, gain } = fix.radio;
            const before = measured(live).join(' · ');
            if (await onUpdateRadio(id, patch) !== false) remember({ radio: id, ...gain, before });
        }
    }

    function findings() {
        const found = [
            ...diagnoseSilence(channel, saved, mutes, player?.volume, state, radios),
            ...diagnose(channel, saved, state, radios),
        ];
        const clear = !found.some(f => !f.hint) && (
            <Alert severity={heard ? 'success' : 'info'}>
                {heard
                    ? 'Nothing wrong found in recent calls. If voices still sound bad, try the other settings here one at a time.'
                    : 'Nothing wrong found, but no calls have been measured yet. The channel may just be quiet. Check again after a call.'}
            </Alert>
        );
        return <>
            {clear}
            {found.map(({ id, title, detail, hint, fix }) => (
                <Alert key={id} severity={hint ? 'info' : 'warning'} sx={{ '& .MuiAlert-message': { flex: 1 } }}>
                    <Typography variant="body2" fontWeight={700}>{title}</Typography>
                    <Typography variant="body2">{detail}</Typography>
                    {fix && !('action' in fix && !player) && (
                        <Box sx={{ mt: 1, display: 'flex', alignItems: 'center', gap: 1, flexWrap: 'wrap' }}>
                            <Button size="small" variant="outlined" color="inherit" onClick={() => void apply(fix)}>{fix.label}</Button>
                            <Typography variant="caption">{effect(fix)}</Typography>
                        </Box>
                    )}
                </Alert>
            ))}
        </>;
    }
}

const effect = (fix: NonNullable<Finding['fix']>) =>
    'channel' in fix ? 'Takes effect when you save.'
        : 'radio' in fix ? `Applies now, to every channel on ${fix.radio.label}.`
            : 'unmute' in fix ? 'Applies now, for everyone listening.'
                : fix.action === 'resume' ? 'Applies now, for everyone listening.' : 'Applies now, in this browser.';
