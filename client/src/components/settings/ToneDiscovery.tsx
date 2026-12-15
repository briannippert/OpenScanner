import { useEffect, useState } from 'react';
import { Alert, Box, Button, FormControlLabel, Switch, Typography } from '@mui/material';
import type { FireToneSet } from '../../types';
import { apiJson } from '../common/apiBase';

interface Candidate {
    channelFrequency: number;
    frequencyA: number;
    frequencyB: number;
    lastHeard: string;
    count: number;
}
interface DiscoveryState { enabled: boolean; candidates: Candidate[] }
interface Props {
    tones: FireToneSet[];
    channelLabel: (mhz: number) => string;
    onReview: (tone: FireToneSet) => void;
}
const endpoint = '/api/firetones/discovery';

async function loadDiscovery(init?: RequestInit) {
    const result = await apiJson<DiscoveryState>(endpoint, init);
    return typeof result?.enabled === 'boolean' && Array.isArray(result.candidates) ? result : null;
}

export default function ToneDiscovery({ tones, channelLabel, onReview }: Props) {
    const [state, setState] = useState<DiscoveryState | null>(null);
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState(false);
    useEffect(() => {
        if (busy) return;
        let active = true;
        async function load() {
            const result = await loadDiscovery();
            if (!active) return;
            if (result) setState(result);
            setError(!result);
        }
        void load();
        const timer = window.setInterval(load, 5000);
        return () => { active = false; window.clearInterval(timer); };
    }, [busy]);

    async function toggle(enabled: boolean) {
        setBusy(true);
        const result = await loadDiscovery({
            method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(enabled),
        });
        if (result) setState(result);
        setError(!result);
        setBusy(false);
    }

    const candidates = state?.candidates.filter(c => !tones.some(t =>
        (t.channelFrequency == null || t.channelFrequency === c.channelFrequency) &&
        Math.abs(t.frequencyA - c.frequencyA) < 5 && Math.abs(t.frequencyB - c.frequencyB) < 5)) ?? [];
    return (
        <Box sx={{ mb: 2 }}>
            <FormControlLabel label="Auto-discover fire tones" control={
                <Switch checked={!!state?.enabled} disabled={!state || busy}
                    onChange={e => void toggle(e.target.checked)} />
            } />
            <Typography variant="body2" color="text.secondary">
                Listen for unknown pages on active channels. Review and save a match to enable alerts.
                The last 100 matches clear when the server restarts.
            </Typography>
            {error && <Alert severity="warning">Could not sync discovery settings.</Alert>}
            {state?.enabled && !candidates.length && <Typography variant="body2">Listening for new tones…</Typography>}
            <Box sx={{ maxHeight: 240, overflowY: 'auto' }}>
                {candidates.map(({ channelFrequency, frequencyA, frequencyB, lastHeard, count }) => (
                    <Box key={[channelFrequency, frequencyA, frequencyB].join('/')}
                        display="flex" alignItems="center" gap={1} py={1}>
                        <Box flexGrow={1}>
                            <Typography variant="body2">{channelLabel(channelFrequency)}</Typography>
                            <Typography variant="caption">
                                {[frequencyA, frequencyB].filter(Boolean).join(' / ')} Hz · {count}× · {new Date(lastHeard).toLocaleString()}
                            </Typography>
                        </Box>
                        <Button onClick={() => onReview({ name: '', frequencyA, frequencyB, channelFrequency })}>Review</Button>
                    </Box>
                ))}
            </Box>
        </Box>
    );
}
