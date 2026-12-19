import { useEffect, useState } from 'react';
import { Box, Typography } from '@mui/material';
import { apiJson } from '../common/apiBase';
import { transmissionQuery, type TransmissionPage } from '../../hooks/useTransmissionPages';
import type { CallLog, Channel } from '../../types';

/** The channel's last recording: whether it has been quiet, and how it sounds without the live stream. */
export default function LastCall({ channel }: { channel: Channel }) {
    const { alphaTag, frequency } = channel;
    // Undefined while loading, null when there is none.
    const [call, setCall] = useState<CallLog | null>();

    useEffect(() => {
        let cancelled = false;
        void apiJson<TransmissionPage>(`/api/transmissions?${transmissionQuery({ channel: alphaTag, frequency, limit: 1 })}`)
            .then(page => { if (!cancelled && page?.items) setCall(page.items[0] ?? null); });
        return () => { cancelled = true; };
    }, [alphaTag, frequency]);

    if (call === undefined) return null;
    if (!call) return <Typography variant="body2" color="text.secondary">No calls have been recorded on this channel.</Typography>;
    return (
        <Box sx={{ display: 'flex', flexDirection: 'column', gap: 1 }}>
            <Typography variant="body2">
                <strong>Last call:</strong> {new Date(call.timestamp).toLocaleString([], { dateStyle: 'medium', timeStyle: 'short' })}
            </Typography>
            {call.audio_path && <>
                <audio controls preload="none" src={`/audio/${call.audio_path}`} aria-label="Last call" style={{ width: '100%', height: 36 }} />
                <Typography variant="caption" color="text.secondary">
                    If this is clear but live audio is missing or choppy, the problem is this browser or its connection, not the radio.
                    If this sounds bad too, it is the reception.
                </Typography>
            </>}
        </Box>
    );
}
