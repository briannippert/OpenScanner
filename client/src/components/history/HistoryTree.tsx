import React, { useState, useEffect, useCallback } from 'react';
import {
    Box, List, ListItemText, ListItemButton, Collapse, Typography,
    IconButton, CircularProgress, Tooltip, Button,
} from '@mui/material';
import { alpha } from '@mui/material/styles';
import { ExpandLess, ExpandMore, Folder, CalendarMonth, Today, Radio, Article } from '@mui/icons-material';
import type { CallLog, Channel } from '../../types';
import { status } from '../../theme/tokens';
import { type LogNodeProps, indent, rowBorder } from './logShared';
import LogItem from './LogItem';

/**
 * A list fetched the first time a Browse tree node is expanded. Tracks loading and
 * failure so the node can show them, instead of sitting open and empty either way.
 */
function useLazyList<T>(url: string) {
    const [items, setItems] = useState<T[]>([]);
    const [status, setStatus] = useState<'idle' | 'loading' | 'loaded' | 'error'>('idle');

    const load = useCallback(() => {
        setStatus('loading');
        fetch(url)
            .then(res => {
                if (!res.ok) throw new Error(`HTTP ${res.status}`);
                return res.json();
            })
            .then((data: T[]) => { setItems(data); setStatus('loaded'); })
            .catch(err => { console.error(`Failed to load ${url}:`, err); setStatus('error'); });
    }, [url]);

    /** Call when the node is being expanded: loads once, and again after a failure. */
    const ensureLoaded = () => { if (status === 'idle' || status === 'error') load(); };

    return { items, setItems, status, load, ensureLoaded };
}

/** Loading / failed / empty row shown inside an expanded tree node. */
const NodeStatus = ({ status, empty, depth, onRetry }: { status: 'idle' | 'loading' | 'loaded' | 'error'; empty: boolean; depth: number; onRetry: () => void }) => {
    if (status === 'loading') {
        return (
            <Box sx={{ ...indent(depth), py: 1, display: 'flex', alignItems: 'center', gap: 1 }} role="status">
                <CircularProgress size={14} />
                <Typography variant="caption" color="text.secondary">Loading…</Typography>
            </Box>
        );
    }
    if (status === 'error') {
        return (
            <Box sx={{ ...indent(depth), py: 0.5, display: 'flex', alignItems: 'center', gap: 1 }} role="alert">
                <Typography variant="caption" color="error">Couldn't load this.</Typography>
                <Button size="small" onClick={onRetry}>Retry</Button>
            </Box>
        );
    }
    if (status === 'loaded' && empty) {
        return (
            <Typography variant="caption" color="text.secondary" sx={{ ...indent(depth), py: 1, display: 'block' }}>
                Nothing here.
            </Typography>
        );
    }
    return null;
};

export const YearNode = ({ year, powerDmsDept, playingId, onPlay, onDelete, onFavoriteToggle }: { year: string; powerDmsDept: string | null } & LogNodeProps) => {
    const [open, setOpen] = useState(false);
    const list = useLazyList<string>(`/api/history/${year}/months`);
    const months = list.items;

    const handleToggle = () => {
        if (!open) list.ensureLoaded();
        setOpen(!open);
    };

    return (
        <>
            <ListItemButton onClick={handleToggle} sx={{ ...indent(1), ...rowBorder }}>
                <Folder sx={{ mr: 2, color: 'text.disabled', fontSize: 20 }} />
                <ListItemText primary={year} primaryTypographyProps={{ fontWeight: 'bold' }} />
                {open ? <ExpandLess /> : <ExpandMore />}
            </ListItemButton>
            <Collapse in={open} timeout="auto" unmountOnExit>
                <NodeStatus status={list.status} empty={months.length === 0} depth={2} onRetry={list.load} />
                <List component="div" disablePadding>
                    {months.map(month => (
                        <MonthNode key={month} year={year} month={month} powerDmsDept={powerDmsDept} playingId={playingId} onPlay={onPlay} onDelete={onDelete} onFavoriteToggle={onFavoriteToggle} />
                    ))}
                </List>
            </Collapse>
        </>
    );
};

const MonthNode = ({ year, month, powerDmsDept, playingId, onPlay, onDelete, onFavoriteToggle }: { year: string; month: string; powerDmsDept: string | null } & LogNodeProps) => {
    const [open, setOpen] = useState(false);
    const list = useLazyList<string>(`/api/history/${year}/${month}/days`);
    const days = list.items;

    const monthNames = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];
    const monthName = monthNames[parseInt(month) - 1] || month;

    const handleToggle = () => {
        if (!open) list.ensureLoaded();
        setOpen(!open);
    };

    return (
        <>
            <ListItemButton onClick={handleToggle} sx={{ ...indent(2), ...rowBorder }}>
                <CalendarMonth sx={{ mr: 2, color: 'text.disabled', fontSize: 18 }} />
                <ListItemText primary={monthName} />
                {open ? <ExpandLess /> : <ExpandMore />}
            </ListItemButton>
            <Collapse in={open} timeout="auto" unmountOnExit>
                <NodeStatus status={list.status} empty={days.length === 0} depth={3} onRetry={list.load} />
                <List component="div" disablePadding>
                    {days.map(day => (
                        <DayNode key={day} year={year} month={month} day={day} powerDmsDept={powerDmsDept} playingId={playingId} onPlay={onPlay} onDelete={onDelete} onFavoriteToggle={onFavoriteToggle} />
                    ))}
                </List>
            </Collapse>
        </>
    );
};

const DayNode = ({ year, month, day, powerDmsDept, playingId, onPlay, onDelete, onFavoriteToggle }: { year: string; month: string; day: string; powerDmsDept: string | null } & LogNodeProps) => {
    const [open, setOpen] = useState(false);
    const list = useLazyList<Channel>(`/api/history/${year}/${month}/${day}/channels`);
    const channels = list.items;
    const [logExists, setLogExists] = useState<boolean | null>(null);

    // Check whether a PowerDMS daily log exists for this date
    useEffect(() => {
        if (!powerDmsDept) return;
        fetch(`/api/powerdms/check/${year}/${month}/${day}`)
            .then(res => res.json())
            .then(data => setLogExists(data.exists ?? false))
            .catch(() => setLogExists(false));
    }, [powerDmsDept, year, month, day]);

    const handleToggle = () => {
        if (!open) list.ensureLoaded();
        setOpen(!open);
    };

    const handleOpenDailyLog = (e: React.MouseEvent) => {
        e.stopPropagation();
        window.open(`/api/powerdms/daily-log/${year}/${month}/${day}`, '_blank');
    };

    return (
        <>
            <ListItemButton onClick={handleToggle} sx={{ ...indent(3), ...rowBorder }}>
                <Today sx={{ mr: 2, color: 'text.disabled', fontSize: 18 }} />
                <ListItemText primary={`Day ${day}`} />
                {powerDmsDept && logExists !== null && (
                    <Tooltip title={logExists ? 'Open PowerDMS Daily Log' : 'No daily log available for this date'} arrow>
                        <span>
                            <IconButton
                                size="small"
                                onClick={handleOpenDailyLog}
                                disabled={!logExists}
                                sx={{ mr: 0.5 }}
                                aria-label="Open PowerDMS daily log"
                            >
                                <Article sx={{ color: logExists ? status.info : 'text.disabled', fontSize: 18 }} />
                            </IconButton>
                        </span>
                    </Tooltip>
                )}
                {open ? <ExpandLess /> : <ExpandMore />}
            </ListItemButton>
            <Collapse in={open} timeout="auto" unmountOnExit>
                <NodeStatus status={list.status} empty={channels.length === 0} depth={4} onRetry={list.load} />
                <List component="div" disablePadding>
                    {channels.map((ch, idx) => (
                        <ChannelNode
                            key={`${ch.frequency}-${idx}`}
                            year={year} month={month} day={day}
                            channel={ch}
                            playingId={playingId} onPlay={onPlay} onDelete={onDelete} onFavoriteToggle={onFavoriteToggle}
                        />
                    ))}
                </List>
            </Collapse>
        </>
    );
};

const ChannelNode = ({ year, month, day, channel, playingId, onPlay, onDelete, onFavoriteToggle }: { year: string; month: string; day: string; channel: Channel } & LogNodeProps) => {
    const [open, setOpen] = useState(false);
    const list = useLazyList<CallLog>(
        `/api/history/filter?year=${year}&month=${month}&day=${day}&alphaTag=${encodeURIComponent(channel.alphaTag)}&frequency=${channel.frequency}`,
    );
    const logs = list.items;
    const setLogs = list.setItems;

    const handleToggle = () => {
        if (!open) list.ensureLoaded();
        setOpen(!open);
    };

    const handleDelete = (id: string) => {
        setLogs(prev => prev.filter(log => log.id !== id));
        onDelete(id);
    };

    return (
        <>
            <ListItemButton onClick={handleToggle} sx={{ ...indent(4), ...rowBorder, bgcolor: open ? alpha('#ffffff', 0.02) : 'transparent' }}>
                <Radio sx={{ mr: 2, color: 'primary.main', fontSize: 16 }} />
                <ListItemText
                    primary={channel.alphaTag || `${channel.frequency} MHz`}
                    secondary={channel.alphaTag ? `${channel.frequency} MHz` : null}
                    primaryTypographyProps={{ fontSize: '0.9rem', color: 'text.primary' }}
                    secondaryTypographyProps={{ fontSize: '0.75rem', color: 'text.secondary' }}
                />
                {open ? <ExpandLess /> : <ExpandMore />}
            </ListItemButton>
            <Collapse in={open} timeout="auto" unmountOnExit>
                <NodeStatus status={list.status} empty={logs.length === 0} depth={5} onRetry={list.load} />
                <List component="div" disablePadding>
                    {logs.map(log => (
                        <LogItem key={log.id} log={log} tree playingId={playingId} onPlay={onPlay} onDelete={handleDelete} onFavoriteToggle={onFavoriteToggle} />
                    ))}
                </List>
            </Collapse>
        </>
    );
};
