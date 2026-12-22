import React, { useState, useEffect, useRef, useContext, memo } from 'react';
import { Box, ListItem, ListItemIcon, ListItemText, Menu, MenuItem, Typography, IconButton, Divider, Tooltip, ButtonBase, Chip } from '@mui/material';
import { alpha } from '@mui/material/styles';
import {
    ExpandLess, ExpandMore, MoreVert, PlayCircleOutline, PlaylistPlay, StopCircle, Delete, Download,
    Star, StarBorder,
} from '@mui/icons-material';
import type { CallLog } from '../../types';
import { CALL_GROUPS, callTypeLabel, groupOf } from '../../lib/callTypes';
import { allRadiosAliased, chainLabel, srcLabel, tgLabel } from '../../lib/aliasLabels';
import { accent, status, surface, text } from '../../theme/tokens';
import { channelColor } from '../ops/opsData';
import TenCodeText from './TenCodeText';
import {
    AliasContext, DeleteContext, DenseContext, GOLD, HIGHLIGHT, HideIncompleteRadioIdsContext, HighlightContext, LAY_OUT_ALL, PlayFromContext,
    type LogNodeProps, denseGrid, formatLogTime, indent, monoFont,
} from './logShared';

type LogItemProps = { log: CallLog; tree?: boolean } & LogNodeProps;

/**
 * Centers a row in the log and, on a phone, in the page that scrolls around it. Only
 * containers the user can scroll are moved: el.scrollIntoView() would also scroll
 * overflow-hidden ancestors, pushing the fire tone-out panel out of view with no way back.
 */
function centerInScrollers(el: HTMLElement) {
    // Rows out of view have a guessed height until they are laid out (see logRowSkipping). Lay them all out for two
    // frames: that gives the right position now, and the browser remembers the heights afterwards.
    const list = el.closest('[data-log-scroll]');
    list?.setAttribute(LAY_OUT_ALL, '');
    requestAnimationFrame(() => requestAnimationFrame(() => list?.removeAttribute(LAY_OUT_ALL)));
    let top = el.getBoundingClientRect().top;
    for (let box = el.parentElement; box; box = box.parentElement) {
        const room = box.scrollHeight - box.clientHeight;
        if (room <= 0 || !/auto|scroll/.test(getComputedStyle(box).overflowY)) continue;
        const wanted = (top - box.getBoundingClientRect().top) - (box.clientHeight - el.clientHeight) / 2;
        const delta = Math.max(-box.scrollTop, Math.min(wanted, room - box.scrollTop));
        box.scrollBy({ top: delta, behavior: 'smooth' });
        top -= delta; // where the row will be once this scroll finishes
    }
}

/** Where the classic layout has no room for five buttons in a row: Play and a menu replace them. */
const COMPACT = '@media (pointer: coarse), (max-width: 599.95px)';

const LogItemInner = ({ log, tree, playingId, onPlay, onDelete, onFavoriteToggle }: LogItemProps) => {
    const [isFavorite, setIsFavorite] = useState(log.isFavorite ?? false);
    const highlight = useContext(HighlightContext);
    const nameFor = useContext(AliasContext);
    const hideIncompleteRadioIds = useContext(HideIncompleteRadioIdsContext);
    const requestDelete = useContext(DeleteContext);
    const playFrom = useContext(PlayFromContext);
    const dense = useContext(DenseContext);
    const itemRef = useRef<HTMLLIElement>(null);
    // A call with an AI summary shows the summary; its message is opened on request.
    const [messageOpen, setMessageOpen] = useState(false);
    const [menuAnchor, setMenuAnchor] = useState<HTMLElement | null>(null);

    // Per-channel SRC/TG display names (fall back to the raw number; raw kept on hover).
    const at = log.alphaTag, fq = log.frequency;
    const showRadioTrail = !hideIncompleteRadioIds || allRadiosAliased(nameFor, log.speakerChain, log.sourceID, at, fq);

    // Scroll into view and briefly flash when this log is the highlight target.
    // The flash is driven imperatively via the Web Animations API so the effect
    // only touches the DOM (no setState) — it returns to the base style on its own.
    useEffect(() => {
        if (!highlight || highlight.id !== log.id) return;
        const el = itemRef.current;
        if (!el) return;
        centerInScrollers(el);
        if (typeof el.animate !== 'function') return;
        const flash = alpha(HIGHLIGHT, 0.28);
        const anim = el.animate(
            [
                { backgroundColor: flash, boxShadow: `inset 3px 0 0 ${HIGHLIGHT}` },
                { backgroundColor: flash, boxShadow: `inset 3px 0 0 ${HIGHLIGHT}`, offset: 0.7 },
                { backgroundColor: 'rgba(0,0,0,0)', boxShadow: `inset 3px 0 0 ${alpha(HIGHLIGHT, 0)}` },
            ],
            { duration: 2000, easing: 'ease-out' }
        );
        return () => anim.cancel();
    }, [highlight, log.id]);

    const toggleFavorite = () => {
        const newValue = !isFavorite;
        setIsFavorite(newValue);
        fetch(`/api/history/${log.id}/favorite`, {
            method: 'PUT',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ isFavorite: newValue })
        })
            .then(() => onFavoriteToggle())
            .catch(err => {
                console.error('Failed to update favorite:', err);
                setIsFavorite(!newValue);
            });
    };


    const transcript = <TenCodeText text={log.transcription} alphaTag={log.alphaTag} frequency={log.frequency} />;

    // The AI summary and where it happened. Only the summary can hold 10-codes; an address can look like one.
    const insightLine = (...more: string[]) => {
        const rest = [log.insight?.matchedAddress || log.insight?.address, ...more].filter(Boolean).join(' · ');
        const summary = log.insight?.summary;
        return <>{summary && <TenCodeText text={summary} alphaTag={log.alphaTag} frequency={log.frequency} />}{summary && rest && ' · '}{rest}</>;
    };

    const playing = playingId === log.id;
    const favoriteButton = (
        <IconButton size="small" onClick={(e) => { e.stopPropagation(); toggleFavorite(); }} aria-label={isFavorite ? 'Remove from favorites' : 'Add to favorites'} title={isFavorite ? 'Remove from favorites' : 'Add to favorites'}>
            {isFavorite
                ? <Star sx={{ color: GOLD, fontSize: 18 }} />
                : <StarBorder sx={{ color: 'text.disabled', fontSize: 18 }} />
            }
        </IconButton>
    );
    const playButton = log.audio_path && (
        <IconButton size="small" onClick={() => onPlay(log.id, log.audio_path!, log.duration, log.alphaTag)} aria-label={playing ? 'Stop playback' : 'Play recording'}>
            {playing
                ? <StopCircle sx={{ color: 'error.main', fontSize: 20 }} />
                : <PlayCircleOutline sx={{ color: 'primary.main', fontSize: 20 }} />
            }
        </IconButton>
    );
    const playFromButton = playFrom && log.audio_path && (
        <IconButton size="small" onClick={() => playFrom(log)} aria-label="Play all from here" title="Play all from here">
            <PlaylistPlay sx={{ color: 'primary.main', fontSize: 20, opacity: 0.7 }} />
        </IconButton>
    );
    const deleteLog = () => (requestDelete ? requestDelete(log, () => onDelete(log.id)) : onDelete(log.id));
    const downloadLink = { href: `/audio/${log.audio_path}`, download: log.audio_path?.split('/').pop() || 'recording.wav' };
    const fileButtons = (
        <>
            {log.audio_path && (
                <IconButton
                    size="small"
                    component="a"
                    {...downloadLink}
                    aria-label="Download recording"
                    title="Download recording"
                >
                    <Download sx={{ color: 'primary.main', fontSize: 20, opacity: 0.7 }} />
                </IconButton>
            )}
            <IconButton
                size="small"
                onClick={deleteLog}
                aria-label="Delete recording"
                title="Delete recording"
            >
                <Delete sx={{ color: 'text.disabled', fontSize: 18 }} />
            </IconButton>
        </>
    );
    const closeMenu = () => setMenuAnchor(null);
    const moreMenu = (
        <>
            <IconButton size="small" onClick={(e) => setMenuAnchor(e.currentTarget)} aria-label="More actions for this recording"
                aria-haspopup="menu" aria-expanded={!!menuAnchor}>
                <MoreVert sx={{ color: 'text.secondary', fontSize: 20 }} />
            </IconButton>
            {menuAnchor && (
                <Menu anchorEl={menuAnchor} open onClose={closeMenu}>
                    {playFrom && log.audio_path && (
                        <MenuItem onClick={() => { closeMenu(); playFrom(log); }}>
                            <ListItemIcon><PlaylistPlay fontSize="small" /></ListItemIcon>
                            Play all from here
                        </MenuItem>
                    )}
                    <MenuItem onClick={() => { closeMenu(); toggleFavorite(); }}>
                        <ListItemIcon>{isFavorite ? <Star fontSize="small" sx={{ color: GOLD }} /> : <StarBorder fontSize="small" />}</ListItemIcon>
                        {isFavorite ? 'Remove from favorites' : 'Add to favorites'}
                    </MenuItem>
                    {log.audio_path && (
                        <MenuItem component="a" {...downloadLink} onClick={closeMenu}>
                            <ListItemIcon><Download fontSize="small" /></ListItemIcon>
                            Download recording
                        </MenuItem>
                    )}
                    <MenuItem onClick={() => { closeMenu(); deleteLog(); }}>
                        <ListItemIcon><Delete fontSize="small" /></ListItemIcon>
                        Delete recording
                    </MenuItem>
                </Menu>
            )}
        </>
    );

    if (dense) {
        const emergency = log.detectedTone === 'EMRG';
        const tone = !emergency ? log.detectedTone : undefined;
        const who = log.speakerChain
            ? chainLabel(nameFor, log.speakerChain, at, fq)
            : log.sourceID != null ? srcLabel(nameFor, log.sourceID, at, fq) : null;
        const badge = (label: string, color: string, solid = false) => (
            <Box component="span" sx={{
                fontSize: '0.6875rem', fontWeight: 700, fontStyle: 'normal', whiteSpace: 'nowrap', px: 0.5, mr: 0.75, borderRadius: 0.5,
                color: solid ? '#fff' : color, bgcolor: solid ? color : 'transparent', border: `1px solid ${alpha(color, 0.6)}`,
            }}>{label}</Box>
        );
        const insightText = log.insight?.isIncident
            ? [log.insight.summary, log.insight.matchedAddress || log.insight.address].filter(Boolean).join(' · ')
            : '';
        const location = log.lat && log.lat !== 0 ? `${log.lat.toFixed(3)}, ${log.lon?.toFixed(3)}` : '';
        // With an AI summary, the summary leads and the message stays folded until asked for.
        const summarized = !!(log.insight?.isIncident && log.insight.summary && log.transcription);
        const messageToggle = summarized && (
            <ButtonBase
                onClick={() => setMessageOpen(o => !o)}
                aria-expanded={messageOpen}
                aria-label={messageOpen ? 'Hide message' : 'Show message'}
                sx={{
                    ...monoFont, fontSize: '0.6875rem', fontWeight: 600, color: 'text.secondary', verticalAlign: 'baseline',
                    px: 0.6, ml: 0.25, borderRadius: 0.75, border: '1px solid', borderColor: surface.borderStrong,
                    // A larger target than the text line has room for.
                    position: 'relative', '&::after': { content: '""', position: 'absolute', inset: '-5px' },
                    '&:hover': { color: 'text.primary', borderColor: 'text.secondary' },
                }}
            >
                {messageOpen ? 'hide message' : 'message'}
                {messageOpen ? <ExpandLess sx={{ fontSize: 13, ml: 0.2 }} /> : <ExpandMore sx={{ fontSize: 13, ml: 0.2 }} />}
            </ButtonBase>
        );
        const message = (italic: boolean) => summarized && messageOpen && (
            <Box component="span" sx={{ display: 'block', mt: 0.3, color: 'text.secondary', fontWeight: 400, fontStyle: italic ? 'italic' : 'normal' }}>
                {transcript}
            </Box>
        );
        const inlineUnit = showRadioTrail && (who || log.targetID != null) && (
            <Box
                component="span"
                title={[log.speakerChain || (log.sourceID != null ? `SRC ${log.sourceID}` : ''), log.targetID != null ? `TG ${log.targetID}` : ''].filter(Boolean).join(' → ')}
                sx={{
                    ...monoFont, fontSize: '0.6875rem', px: 0.6, py: '1px', mr: 0.75, borderRadius: '4px',
                    bgcolor: 'rgba(255,255,255,0.045)', border: `1px solid ${surface.border}`,
                    whiteSpace: 'nowrap', display: 'inline-block', verticalAlign: 'baseline',
                }}
            >
                <span style={{ color: status.warn }}>{who ?? '?'}</span>
                <span style={{ color: text.disabled }}> → </span>
                <span style={{ color: status.info }}>{tgLabel(nameFor, log.targetID, at, fq)}</span>
            </Box>
        );
        const marks = (
            <>
                {isFavorite && <Star sx={{ color: GOLD, fontSize: 13, verticalAlign: '-2px', mr: 0.5 }} />}
                {inlineUnit}
                {emergency && badge('! EMRG', status.error, true)}
                {tone && badge(log.detectedTone!, status.warn)}
                {log.insight?.isIncident && badge(callTypeLabel(log.insight.callType), CALL_GROUPS[groupOf(log.insight.callType)].color)}
            </>
        );
        if (dense === 'touch') {
            return (
                <ListItem
                    ref={itemRef}
                data-log-row
                    disablePadding
                    sx={{
                        ...(tree ? indent(5) : { pl: 1.25 }), pr: 0.5, py: 0.6, display: 'flex', alignItems: 'center', gap: 1,
                        borderBottom: '1px solid', borderColor: alpha(surface.border, 0.6),
                        bgcolor: emergency ? alpha(status.error, 0.08) : playing ? alpha(accent.main, 0.06) : tone ? alpha(status.warn, 0.05) : 'transparent',
                    }}
                >
                    <Box sx={{ width: 3, alignSelf: 'stretch', borderRadius: 1, bgcolor: channelColor(log.alphaTag), flexShrink: 0 }} />
                    <Box sx={{ minWidth: 0, flex: 1 }}>
                        <Box sx={{ display: 'flex', alignItems: 'baseline', gap: 1, minWidth: 0 }}>
                            <Typography sx={{ fontSize: '0.82rem', fontWeight: 700, color: 'text.primary', minWidth: 0 }} noWrap>
                                {log.alphaTag || `${log.frequency.toFixed(3)} MHz`}
                            </Typography>
                            <Typography sx={{ ...monoFont, fontSize: '0.6875rem', color: 'text.disabled', whiteSpace: 'nowrap', flexShrink: 0 }}>
                                {formatLogTime(log.timestamp)}{log.duration ? ` · ${log.duration.toFixed(1)}s` : ''}
                            </Typography>
                        </Box>
                        {summarized ? (
                            <Typography component="div" sx={{ fontSize: '0.8rem', fontWeight: 600, color: 'text.primary', mt: 0.2, overflowWrap: 'anywhere' }}>
                                {marks}{insightText ? insightLine(location) : location}
                                <Box component="span" sx={{ display: 'inline-block', ml: 0.5 }}>{messageToggle}</Box>
                                {message(true)}
                            </Typography>
                        ) : (
                            <>
                                {(insightText || location) && (
                                    <Typography sx={{ fontSize: '0.72rem', color: 'text.primary', mt: 0.2 }}>
                                        {insightText ? insightLine(location) : location}
                                    </Typography>
                                )}
                                {/* No hover on a touch screen, so the whole transcript is shown. */}
                                <Typography sx={{ fontSize: '0.78rem', color: log.transcription ? 'text.secondary' : 'text.disabled', mt: 0.2, overflowWrap: 'anywhere' }}>
                                    {marks}{transcript}
                                </Typography>
                            </>
                        )}
                    </Box>
                    <Box sx={{ display: 'flex', flexShrink: 0 }}>{playButton}{moreMenu}</Box>
                </ListItem>
            );
        }
        return (
            <ListItem
                ref={itemRef}
                data-log-row
                disablePadding
                sx={{
                    ...denseGrid,
                    ...(tree ? indent(5) : { pl: 1.5 }),
                    pr: 1.5, py: 0.5, minHeight: 31, position: 'relative',
                    borderBottom: '1px solid', borderColor: alpha(surface.border, 0.6),
                    bgcolor: emergency ? alpha(status.error, 0.08) : playing ? alpha(accent.main, 0.06) : tone ? alpha(status.warn, 0.05) : 'transparent',
                    animation: 'rowEnter 220ms ease',
                    '&:hover': { bgcolor: 'surface.raised' },
                    '&:hover .row-actions, &:focus-within .row-actions': { opacity: 1 },
                    '&:hover .row-duration, &:focus-within .row-duration': { opacity: 0 },
                }}
            >
                <Typography sx={{ ...monoFont, fontSize: '0.72rem', color: 'text.secondary', whiteSpace: 'nowrap' }}>
                    {formatLogTime(log.timestamp)}
                </Typography>
                {/* Shares the channel's grid cell, so it can span the row while the name stays on the first line. */}
                <Box data-channel-line aria-hidden sx={{ gridColumn: 2, gridRow: 1, alignSelf: 'stretch', width: 3, borderRadius: 1, bgcolor: channelColor(log.alphaTag) }} />
                <Box sx={{ gridColumn: 2, gridRow: 1, pl: 1.25, minWidth: 0 }} title={[`${log.frequency.toFixed(4)} MHz`, location].filter(Boolean).join(' · ')}>
                    <Typography sx={{ fontSize: '0.8rem', fontWeight: 600, color: 'text.primary' }} noWrap>
                        {log.alphaTag || `${log.frequency.toFixed(3)} MHz`}
                    </Typography>
                </Box>
                {/* Wraps, so a long transmission is always shown in full. */}
                <Typography component="div" title={location || undefined}
                    sx={{ fontSize: '0.8rem', lineHeight: 1.45, color: log.transcription || insightText ? 'text.primary' : 'text.disabled', minWidth: 0, overflowWrap: 'anywhere' }}>
                    {marks}
                    {summarized ? (
                        <>
                            <Box component="span" sx={{ fontWeight: 600, mr: 0.5 }}>{insightLine()}</Box>
                            {messageToggle}
                            {message(true)}
                        </>
                    ) : (
                        <>
                            {insightText && <Box component="span" sx={{ fontWeight: 600, mr: 0.75 }}>{insightLine()}{log.transcription ? ' —' : ''}</Box>}
                            {transcript}
                        </>
                    )}
                </Typography>
                {/* The other buttons take the duration's place on hover, so they never cover the transcript. */}
                <Box sx={{
                    position: 'relative', alignSelf: 'start', height: 22, display: 'flex', alignItems: 'center',
                    '& .MuiIconButton-root': { width: 24, height: 24, p: 0 },
                }}>
                    {playButton}
                    <Typography className="row-duration" sx={{ ...monoFont, fontSize: '0.7rem', color: 'text.secondary', ml: 'auto', transition: 'opacity 120ms' }}>
                        {log.duration ? `${log.duration.toFixed(1)}s` : ''}
                    </Typography>
                    <Box className="row-actions" sx={{ position: 'absolute', right: 0, display: 'flex', opacity: 0, transition: 'opacity 120ms' }}>
                        {playFromButton}{favoriteButton}{fileButtons}
                    </Box>
                </Box>
            </ListItem>
        );
    }

    return (
        <React.Fragment>
            <ListItem
                ref={itemRef}
                data-log-row
                sx={{
                    // Flat contexts (Recent/Favorites/Search) left-justify; only the
                    // history tree indents rows to sit under their channel node.
                    ...(tree ? indent(5) : { pl: 2 }),
                    pr: 2,
                    py: 1,
                    '& .MuiListItemSecondaryAction-root': { right: 8 },
                    bgcolor: alpha('#000000', 0.2),
                    animation: 'rowEnter 220ms ease',
                }}
                secondaryAction={
                    <Box sx={{ display: 'flex', gap: 0.5 }}>
                        <Box sx={{ display: 'flex', gap: 0.5, [COMPACT]: { display: 'none' } }}>{favoriteButton}</Box>
                        {playButton}
                        <Box sx={{ display: 'flex', gap: 0.5, [COMPACT]: { display: 'none' } }}>{playFromButton}{fileButtons}</Box>
                        <Box sx={{ display: 'none', [COMPACT]: { display: 'flex' } }}>{moreMenu}</Box>
                    </Box>
                }
            >
                <ListItemText
                    sx={{ pr: 18, [COMPACT]: { pr: 11.5 } }}
                    primary={
                        <Box display="flex" alignItems="center" justifyContent="space-between" gap={1}>
                            <Typography sx={{ color: 'text.primary', fontWeight: 'bold', fontSize: '0.85rem', lineHeight: 1.2 }}>
                                {log.alphaTag}
                            </Typography>
                            <Box display="flex" alignItems="center" gap={0.75} flexShrink={0}>
                                {log.detectedTone && (
                                    log.detectedTone === 'EMRG' ? (
                                        <Typography variant="caption" sx={{
                                            color: '#fff', fontWeight: 'bold', fontSize: '11px',
                                            bgcolor: status.error, border: `1px solid ${alpha(status.error, 0.6)}`,
                                            px: 0.6, py: 0.1, borderRadius: 0.5, letterSpacing: 0.5,
                                        }}>
                                            ! EMRG
                                        </Typography>
                                    ) : (
                                        <Typography variant="caption" sx={{ color: status.error, fontWeight: 'bold', fontSize: '11px', border: `1px solid ${status.error}`, px: 0.5, borderRadius: 0.5 }}>
                                            {log.detectedTone}
                                        </Typography>
                                    )
                                )}
                                {log.duration && (
                                    <Typography variant="caption" sx={{ color: 'text.disabled', fontSize: '0.7rem', ...monoFont }}>
                                        {log.duration.toFixed(1)}s
                                    </Typography>
                                )}
                            </Box>
                        </Box>
                    }
                    secondary={
                        <Box component="span" display="block">
                            <Box display="flex" alignItems="center" gap={0.75} mt={0.3} flexWrap="wrap">
                                <Typography variant="caption" sx={{ ...monoFont, color: 'text.disabled', fontSize: '0.6875rem' }}>
                                    {formatLogTime(log.timestamp)}
                                </Typography>
                                <Typography variant="caption" sx={{ color: 'surface.borderStrong', fontSize: '0.6875rem' }}>·</Typography>
                                <Typography variant="caption" sx={{ ...monoFont, color: 'text.disabled', fontSize: '0.6875rem' }}>
                                    {log.frequency.toFixed(3)} MHz
                                </Typography>
                                {showRadioTrail && (log.speakerChain || log.sourceID || log.targetID) && (
                                    <>
                                        <Typography variant="caption" sx={{ color: 'surface.borderStrong', fontSize: '0.6875rem' }}>·</Typography>
                                        <Box display="flex" alignItems="center" gap={0.4}>
                                            {log.speakerChain ? (
                                                <>
                                                    <Tooltip title={log.speakerChain}>
                                                        <Typography variant="caption" sx={{ color: status.warn, fontSize: '0.7rem', ...monoFont, fontWeight: 'bold' }}>
                                                            {chainLabel(nameFor, log.speakerChain, at, fq)}
                                                        </Typography>
                                                    </Tooltip>
                                                    {log.targetID && (
                                                        <>
                                                            <Typography variant="caption" sx={{ color: 'text.disabled', fontSize: '0.6875rem' }}>→</Typography>
                                                            <Typography variant="caption" sx={{ color: 'text.disabled', fontSize: '0.6875rem', ...monoFont }}>TG</Typography>
                                                            <Tooltip title={String(log.targetID)}>
                                                                <Typography variant="caption" sx={{ color: status.info, fontSize: '0.7rem', ...monoFont, fontWeight: 'bold' }}>
                                                                    {tgLabel(nameFor, log.targetID, at, fq)}
                                                                </Typography>
                                                            </Tooltip>
                                                        </>
                                                    )}
                                                </>
                                            ) : (
                                                <>
                                                    <Typography variant="caption" sx={{ color: 'text.disabled', fontSize: '0.6875rem', ...monoFont }}>SRC</Typography>
                                                    <Tooltip title={log.sourceID != null ? String(log.sourceID) : ''}>
                                                        <Typography variant="caption" sx={{ color: status.warn, fontSize: '0.7rem', ...monoFont, fontWeight: 'bold' }}>
                                                            {srcLabel(nameFor, log.sourceID, at, fq)}
                                                        </Typography>
                                                    </Tooltip>
                                                    <Typography variant="caption" sx={{ color: 'text.disabled', fontSize: '0.6875rem' }}>→</Typography>
                                                    <Typography variant="caption" sx={{ color: 'text.disabled', fontSize: '0.6875rem', ...monoFont }}>TG</Typography>
                                                    <Tooltip title={log.targetID != null ? String(log.targetID) : ''}>
                                                        <Typography variant="caption" sx={{ color: status.info, fontSize: '0.7rem', ...monoFont, fontWeight: 'bold' }}>
                                                            {tgLabel(nameFor, log.targetID, at, fq)}
                                                        </Typography>
                                                    </Tooltip>
                                                </>
                                            )}
                                        </Box>
                                    </>
                                )}
                                {log.lat && log.lat !== 0 && (
                                    <>
                                        <Typography variant="caption" sx={{ color: 'surface.borderStrong', fontSize: '0.6875rem' }}>·</Typography>
                                        <Typography variant="caption" sx={{ color: 'text.disabled', fontSize: '0.6875rem', ...monoFont }}>
                                            {log.lat.toFixed(3)}, {log.lon?.toFixed(3)}
                                        </Typography>
                                    </>
                                )}
                            </Box>
                            {log.insight?.isIncident && (
                                <Box sx={{ display: 'flex', alignItems: 'center', gap: 0.75, mt: 0.4, minWidth: 0 }}>
                                    <Chip
                                        size="small"
                                        label={callTypeLabel(log.insight.callType)}
                                        sx={{
                                            height: 18, fontSize: '0.6875rem', fontWeight: 700, flexShrink: 0,
                                            bgcolor: 'surface.overlay', color: 'text.primary',
                                            borderLeft: '3px solid', borderLeftColor: CALL_GROUPS[groupOf(log.insight.callType)].color,
                                        }}
                                    />
                                    <Typography variant="caption" noWrap sx={{ color: 'text.primary', fontSize: '0.7rem', minWidth: 0 }}>
                                        {insightLine()}
                                    </Typography>
                                </Box>
                            )}
                            {log.transcription && (
                                <Typography variant="body2" sx={{ color: 'text.secondary', fontStyle: 'italic', fontSize: '0.72rem', mt: 0.4, lineHeight: 1.3 }}>
                                    "{transcript}"
                                </Typography>
                            )}
                        </Box>
                    }
                    secondaryTypographyProps={{ component: 'div' }}
                />
            </ListItem>
            <Divider component="li" sx={{ borderColor: 'surface.border' }} />
        </React.Fragment>
    );
};

/**
 * A row is a dozen MUI components, and a list holds up to 100 of them, so rows
 * must not re-render unless something they show changed. `playingId` is compared
 * by what it means to this row (is *this* recording playing?), so starting
 * playback re-renders two rows rather than all of them.
 */
const LogItem = memo(LogItemInner, (a, b) =>
    a.log === b.log &&
    a.tree === b.tree &&
    a.onPlay === b.onPlay &&
    a.onDelete === b.onDelete &&
    a.onFavoriteToggle === b.onFavoriteToggle &&
    (a.playingId === a.log.id) === (b.playingId === b.log.id));

export default LogItem;
