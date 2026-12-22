import { memo, useEffect, useRef, useState } from 'react';
import { Box, Typography, IconButton, Collapse, List, ListItemButton, Tooltip, ButtonBase } from '@mui/material';
import { alpha } from '@mui/material/styles';
import NotificationsActiveIcon from '@mui/icons-material/NotificationsActive';
import DeleteSweepIcon from '@mui/icons-material/DeleteSweep';
import ExpandMoreIcon from '@mui/icons-material/ExpandMore';
import ExpandLessIcon from '@mui/icons-material/ExpandLess';
import LaunchIcon from '@mui/icons-material/Launch';
import type { CallLog, RadioEvent } from '../../types';
import { status } from '../../theme/tokens';
import EmptyState from '../common/EmptyState';
import ConfirmDialog from '../common/ConfirmDialog';

interface EventLogProps {
    events: RadioEvent[];
    onClear: () => void;
    onEventClick?: (event: RadioEvent) => void;
    /**
     * Lookup of a tone-out's recording id → its transcription. A present key with a
     * null value means the recording exists but isn't transcribed yet (shows a
     * "Transcribing…" placeholder); a missing key means the recording isn't in the
     * recent window so no transcription is shown.
     */
    transcriptions?: Map<string, string | null>;
    /** A smaller, one-line header for a narrow column (the Ops layout's right rail). */
    compact?: boolean;
}

const formatDetail = (e: RadioEvent): string => {
    if (e.toneA != null && e.toneB) return `${e.toneA.toFixed(0)} / ${e.toneB.toFixed(0)} Hz`;
    if (e.toneA != null) return `${e.toneA.toFixed(0)} Hz`;
    return '';
};

function EventLog({ events, onClear, onEventClick, transcriptions, compact = false }: EventLogProps) {
    const [open, setOpen] = useState(true);
    const [confirmClear, setConfirmClear] = useState(false);

    // Transcriptions for older tone-outs whose recording has scrolled out of the
    // live window: fetched on demand by recording id (null = fetched, no text).
    // Mirrors TransmissionLog's linked-recording fetch — setState happens only in
    // the async callback, never synchronously in the effect.
    const [fetched, setFetched] = useState<Map<string, string | null>>(new Map());
    const attempted = useRef<Set<string>>(new Set());

    useEffect(() => {
        const missing = events
            .map(e => e.transmissionId)
            .filter((id): id is string => !!id && !transcriptions?.has(id) && !attempted.current.has(id));
        if (missing.length === 0) return;
        let cancelled = false;
        // One request per 200 ids (the endpoint's batch limit) rather than one per event.
        for (let i = 0; i < missing.length; i += 200) {
            const chunk = missing.slice(i, i + 200);
            chunk.forEach(id => attempted.current.add(id));
            fetch(`/api/transmissions?ids=${chunk.map(encodeURIComponent).join(',')}`)
                .then(res => (res.ok ? res.json() : null))
                .then((page: { items: CallLog[] } | null) => {
                    if (cancelled || !page) return;
                    const byId = new Map(page.items.map(l => [l.id, l.transcription ?? null]));
                    setFetched(prev => {
                        const next = new Map(prev);
                        // Ids the server no longer has are recorded as fetched-with-no-text.
                        for (const id of chunk) next.set(id, byId.get(id) ?? null);
                        return next;
                    });
                })
                .catch(() => { /* leave unfetched; rows simply show no transcription */ });
        }
        return () => { cancelled = true; };
    }, [events, transcriptions]);

    return (
        <Box sx={{ borderBottom: '1px solid', borderColor: 'surface.border', flexShrink: 0 }}>
            <Box display="flex" alignItems="center" justifyContent="space-between" sx={{ pr: 1 }}>
                {/* Accessible toggle: real button with aria-expanded + keyboard support. */}
                <ButtonBase
                    onClick={() => setOpen(o => !o)}
                    aria-expanded={open}
                    aria-label={`Tone-outs and emergencies, ${events.length} events. ${open ? 'Collapse' : 'Expand'}`}
                    sx={{ flexGrow: 1, minWidth: 0, justifyContent: 'flex-start', px: 1.5, py: 1, borderRadius: 1 }}
                >
                    <Box display="flex" alignItems="center" gap={1} width="100%">
                        <NotificationsActiveIcon sx={{ color: status.warn, fontSize: 18 }} />
                        <Typography noWrap={compact} sx={compact
                            ? { color: 'text.secondary', fontWeight: 700, fontSize: '0.6875rem', letterSpacing: '0.04em', minWidth: 0 }
                            : { color: 'text.primary', fontWeight: 700, fontSize: '0.8rem', letterSpacing: 0.5 }}>
                            TONE-OUTS &amp; EMERGENCIES
                        </Typography>
                        <Typography sx={{ color: 'text.secondary', fontSize: '0.75rem' }}>({events.length})</Typography>
                        <Box flexGrow={1} />
                        {open ? <ExpandLessIcon fontSize="small" sx={{ color: 'text.secondary' }} /> : <ExpandMoreIcon fontSize="small" sx={{ color: 'text.secondary' }} />}
                    </Box>
                </ButtonBase>
                {events.length > 0 && (
                    <Tooltip title="Clear events">
                        <IconButton size="small" onClick={() => setConfirmClear(true)} sx={{ color: 'text.secondary' }} aria-label="Clear events">
                            <DeleteSweepIcon fontSize="small" />
                        </IconButton>
                    </Tooltip>
                )}
            </Box>

            <Collapse in={open} timeout="auto" unmountOnExit>
                {events.length === 0 ? (
                    <EmptyState dense icon={<NotificationsActiveIcon />} title="No tone-outs or emergencies yet" hint="Detected fire tone-outs and radio emergencies will appear here." />
                ) : (
                    <List dense disablePadding sx={{ maxHeight: 200, overflowY: 'auto' }}>
                        {events.map(e => {
                            const clickable = !!e.transmissionId && !!onEventClick;
                            const inLiveWindow = !!e.transmissionId && !!transcriptions?.has(e.transmissionId);
                            const transcription = e.transmissionId
                                ? (transcriptions?.get(e.transmissionId) ?? fetched.get(e.transmissionId) ?? undefined)
                                : undefined;
                            // Only recent (live-window) recordings show a "Transcribing…" state;
                            // an older fetched recording with no text just renders nothing.
                            const pending = !transcription && inLiveWindow;
                            const emergency = e.type === 'EMERGENCY';
                            const accent = emergency ? status.error : status.warn;
                            return (
                                <ListItemButton
                                    key={e.id}
                                    disableRipple={!clickable}
                                    onClick={clickable ? () => onEventClick!(e) : undefined}
                                    title={clickable ? 'Jump to this recording in the history' : undefined}
                                    sx={{
                                        px: 1.5, py: 0.5, borderTop: '1px solid', borderColor: 'surface.base',
                                        cursor: clickable ? 'pointer' : 'default',
                                        bgcolor: emergency ? alpha(status.error, 0.06) : undefined,
                                        '&:hover': clickable ? { bgcolor: alpha(accent, 0.1) } : { bgcolor: 'transparent' },
                                    }}
                                >
                                    <Box display="flex" alignItems="center" gap={1} width="100%">
                                        <Typography
                                            variant="caption"
                                            sx={{
                                                color: accent, fontWeight: 'bold', fontSize: '11px',
                                                border: '1px solid', borderColor: alpha(accent, 0.5),
                                                px: 0.6, py: 0.1, borderRadius: 0.5, letterSpacing: 0.5, flexShrink: 0,
                                            }}
                                        >
                                            {emergency ? 'EMRG' : 'TONE'}
                                        </Typography>
                                        <Box flexGrow={1} minWidth={0}>
                                            <Typography sx={{ color: 'text.primary', fontSize: '0.8rem', lineHeight: 1.2 }} noWrap>
                                                {e.label}
                                            </Typography>
                                            <Typography sx={{ color: 'text.secondary', fontSize: '0.7rem' }} noWrap>
                                                {formatDetail(e)}
                                                {e.alphaTag ? ` · ${e.alphaTag}` : e.frequency ? ` · ${e.frequency.toFixed(4)} MHz` : ''}
                                            </Typography>
                                            {transcription ? (
                                                <Typography
                                                    sx={{ color: 'text.secondary', fontStyle: 'italic', fontSize: '0.7rem', lineHeight: 1.25, mt: 0.25 }}
                                                    noWrap
                                                    title={transcription}
                                                >
                                                    “{transcription}”
                                                </Typography>
                                            ) : pending ? (
                                                <Typography sx={{ color: 'text.disabled', fontStyle: 'italic', fontSize: '0.7rem', lineHeight: 1.25, mt: 0.25 }}>
                                                    Transcribing…
                                                </Typography>
                                            ) : null}
                                        </Box>
                                        {clickable && <LaunchIcon sx={{ color: alpha(accent, 0.6), fontSize: 14, flexShrink: 0 }} />}
                                        <Typography sx={{ color: 'text.disabled', fontSize: '0.7rem', flexShrink: 0 }}>
                                            {new Date(e.timestamp).toLocaleTimeString()}
                                        </Typography>
                                    </Box>
                                </ListItemButton>
                            );
                        })}
                    </List>
                )}
            </Collapse>

            <ConfirmDialog
                open={confirmClear}
                title="Clear tone-outs and emergencies?"
                confirmLabel="Clear"
                onConfirm={() => { setConfirmClear(false); onClear(); }}
                onCancel={() => setConfirmClear(false)}
            >
                This removes all {events.length} event{events.length === 1 ? '' : 's'} from the list.
                The recordings themselves are kept.
            </ConfirmDialog>
        </Box>
    );
}

// Memoized: the app re-renders on every scanner state update, which rarely changes these props.
export default memo(EventLog);
