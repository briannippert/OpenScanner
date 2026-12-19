import { useContext, useState } from 'react';
import { Alert, Box, Button, Typography } from '@mui/material';
import HearingIcon from '@mui/icons-material/Hearing';
import { LiveStateContext } from '../common/LiveStateContext';
import type { RadioPatch } from '../../hooks/useRadios';
import { diagnose, liveReception, p25FailureRate } from '../../lib/reception';
import type { Channel, RadiosResponse } from '../../types';

interface Props {
    /** The channel as edited so far. */
    channel: Channel;
    /** The channel as the scanner has it. */
    saved: Channel;
    radios: RadiosResponse | null;
    onChangeChannel: (patch: Partial<Channel>) => void;
    onUpdateRadio: (id: string, patch: RadioPatch) => void;
}

/** How a channel is being received right now, and a check for what makes it sound bad. */
export default function ReceptionPanel({ channel, saved, radios, onChangeChannel, onUpdateRadio }: Props) {
    const state = useContext(LiveStateContext);
    const [checking, setChecking] = useState(false);
    const { live, sdr, radio } = liveReception(saved, state, radios);
    const failed = p25FailureRate(live?.quality);
    const heard = live?.snrDb != null || !!live?.quality?.checks;

    const name = (radio ?? sdr)?.label;
    const readings = live ? [
        name && `On ${name}`,
        live.currentSignalDb != null && `signal now ${live.currentSignalDb.toFixed(0)} dB`,
        live.snrDb != null ? `recent calls ${live.snrDb.toFixed(0)} dB above noise` : !heard && 'no calls measured yet',
        failed != null && `${Math.round(failed * 100)}% of P25 checks failed`,
    ].filter(Boolean).join(' · ') : 'No live readings. They appear while an SDR fast-scans this channel.';

    return (
        <Box sx={{ display: 'flex', flexDirection: 'column', gap: 1 }}>
            <Box sx={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: 1.5, flexWrap: 'wrap' }}>
                <Typography variant="body2" color="text.secondary" data-testid="reception" sx={{ flex: '1 1 220px' }}>{readings}</Typography>
                <Button size="small" variant="outlined" startIcon={<HearingIcon />} aria-expanded={checking}
                    onClick={() => setChecking(!checking)}>
                    This channel sounds bad
                </Button>
            </Box>
            {checking && findings()}
        </Box>
    );

    function findings() {
        const found = diagnose(channel, saved, state, radios);
        if (!found.length) return (
            <Alert severity="info">
                {heard
                    ? 'Nothing wrong found in recent calls. If voices still sound bad, try the other settings here one at a time.'
                    : 'Nothing wrong found yet, but no calls have been measured. Check again after the channel has been active.'}
            </Alert>
        );
        return found.map(({ id, title, detail, fix }) => (
            <Alert key={id} severity="warning" sx={{ '& .MuiAlert-message': { flex: 1 } }}>
                <Typography variant="body2" fontWeight={700}>{title}</Typography>
                <Typography variant="body2">{detail}</Typography>
                {fix && (
                    <Box sx={{ mt: 1, display: 'flex', alignItems: 'center', gap: 1, flexWrap: 'wrap' }}>
                        <Button size="small" variant="outlined" color="inherit"
                            onClick={() => ('radio' in fix ? onUpdateRadio(fix.radio.id, fix.radio.patch) : onChangeChannel(fix.channel))}>
                            {fix.label}
                        </Button>
                        <Typography variant="caption">
                            {'radio' in fix ? `Applies now, to every channel on ${fix.radio.label}.` : 'Takes effect when you save.'}
                        </Typography>
                    </Box>
                )}
            </Alert>
        ));
    }
}
