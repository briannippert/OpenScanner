import React, { useState, useEffect, useCallback, useMemo, useRef, memo } from 'react';
import {
    Box, List, Typography, IconButton, TextField, CircularProgress,
    InputAdornment, Button, useMediaQuery, Chip,
} from '@mui/material';
import { alpha } from '@mui/material/styles';
import {
    Folder, Search, Star, StarBorder, History as HistoryIcon,
    Link as LinkIcon, SearchOff, Inbox, Campaign, Close, ReportProblem, Layers, FilterAlt,
} from '@mui/icons-material';
import type { CallLog, IncidentSummary, MapCall } from '../../types';
import { type NameFor } from '../../lib/aliasLabels';
import { scopeParams, type CallScope } from '../../lib/callScope';
import { useNarrow } from '../../hooks/useNarrow';
import { useHideIncompleteRadioIds } from '../../hooks/useRadioIdVisibility';
import { apiJson } from '../common/apiBase';
import EmptyState from '../common/EmptyState';
import PanelSkeleton from '../common/PanelSkeleton';
import SegmentedControl from '../common/SegmentedControl';
import ConfirmDialog from '../common/ConfirmDialog';
import { transmissionQuery, useTransmissionPages, type PageStatus } from '../../hooks/useTransmissionPages';
import {
    AliasContext, DeleteContext, DenseContext, HideIncompleteRadioIdsContext, type DenseMode, HIGHLIGHT, HighlightContext, PlayFromContext,
    type HighlightRequest, type LogFilter, type LogNodeProps, type LogTab, type RequestDelete, denseGrid,
    filterParams, formatLogTime, logRowSkipping, matchesFilter, monoFont, rowBorder,
} from './logShared';
import { groupCallLogs } from './logGrouping';
import IncidentGroupCard from './IncidentGroupCard';
import LogItem from './LogItem';
import { YearNode } from './HistoryTree';

const GROUP_BY_INCIDENT_KEY = 'openscanner.groupByIncident';

interface Props {
    liveLogs: CallLog[];
    playingId: string | null;
    onPlay: (id: string, path: string, duration?: number, label?: string) => void;
    /** Plays a call and every later one in the list. */
    onPlayFrom?: (log: CallLog) => void;
    /** Told which calls the list shows, newest first, so playback can move along them. */
    onCallsShown?: (calls: readonly CallLog[]) => void;
    onDelete: (id: string) => void;
    highlight?: HighlightRequest | null;
    /** False while the initial history fetch is in flight (drives skeletons). */
    loaded?: boolean;
    /** Recording ids referenced by fire tone-out events (for the Tone-outs filter). */
    toneOutIds?: Set<string>;
    /** Resolves per-channel display names for SRC/TG. */
    nameFor?: NameFor;
    /** One line per recording and a one-row toolbar (the Ops layout). */
    dense?: boolean;
    /** Shows the AI-powered "Group by incident" toggle when AI mode is active. */
    aiEnabled?: boolean;
    /** Live INCIDENT_SUMMARY updates keyed by incidentId. */
    incidentSummaries?: ReadonlyMap<string, IncidentSummary>;
    /** Shows only this slice of the history (opened from the Statistics page), until cleared. */
    scope?: CallScope | null;
    /** Goes back to every call. */
    onClearScope?: () => void;
}

const TransmissionLog: React.FC<Props> = ({
    liveLogs, playingId, onPlay, onPlayFrom, onCallsShown, onDelete, highlight, loaded = true, toneOutIds, nameFor, dense = false,
    aiEnabled = false, incidentSummaries, scope = null, onClearScope,
}) => {
    // Touch rows when there is no hover, or any coarse pointer (a touch laptop
    // reports hover, but a tap there could hit the hidden row buttons).
    const noHover = useMediaQuery('(hover: none), (any-pointer: coarse)');
    // By the room the list has, not the window: an open sidebar can leave little of a wide one.
    const panel = useRef<HTMLDivElement>(null);
    const narrow = useNarrow(panel, 600);
    const [hideIncompleteRadioIds] = useHideIncompleteRadioIds();
    const denseMode: DenseMode = dense ? (noHover || narrow ? 'touch' : 'line') : false;
    const [searchQuery, setSearchQuery] = useState('');
    const [debouncedQuery, setDebouncedQuery] = useState('');
    const [years, setYears] = useState<string[]>([]);
    const [tab, setTab] = useState<LogTab>('recent');
    const [filter, setFilter] = useState<LogFilter>('all');
    const [powerDmsDept, setPowerDmsDept] = useState<string | null>(null);
    const [linkedLog, setLinkedLog] = useState<CallLog | null>(null);
    const [groupByIncident, setGroupByIncident] = useState<boolean>(() => {
        try { return localStorage.getItem(GROUP_BY_INCIDENT_KEY) === 'true'; } catch { return false; }
    });
    const [fetchedSummaries, setFetchedSummaries] = useState<Map<string, IncidentSummary>>(() => new Map());

    const toggleGroupByIncident = useCallback(() => {
        setGroupByIncident(prev => {
            const next = !prev;
            try { localStorage.setItem(GROUP_BY_INCIDENT_KEY, String(next)); } catch { /* storage unavailable */ }
            return next;
        });
    }, []);

    const groupingActive = aiEnabled && groupByIncident;

    // Fetch existing multi-call incident summaries when grouping is active so cards show AI headlines immediately.
    useEffect(() => {
        if (!groupingActive) return;
        let cancelled = false;
        const since = new Date(Date.now() - 24 * 3_600_000).toISOString();
        void apiJson<MapCall[]>(`/api/ai/incidents?since=${encodeURIComponent(since)}&limit=250`).then(calls => {
            if (cancelled || !calls) return;
            const map = new Map<string, IncidentSummary>();
            for (const c of calls) {
                if (c.incidentId && c.incidentSummary) map.set(c.incidentId, c.incidentSummary);
            }
            if (map.size > 0) setFetchedSummaries(map);
        });
        return () => { cancelled = true; };
    }, [groupingActive]);

    const mergedSummaries = useMemo(() => {
        if (!groupingActive) return undefined;
        if (!incidentSummaries || incidentSummaries.size === 0) return fetchedSummaries;
        const next = new Map(fetchedSummaries);
        for (const [k, v] of incidentSummaries) next.set(k, v);
        return next;
    }, [groupingActive, fetchedSummaries, incidentSummaries]);

    // Rows keep their own star state, and the Favorites tab refetches whenever it is
    // opened, so a toggle needs no list refresh. Stable identity: rows are memoized.
    const handleFavoriteToggle = useCallback(() => {}, []);

    // When a new highlight arrives, expand Recent Activity and clear any active
    // search so the target item is rendered and can be scrolled into view. This
    // adjusts state during render in response to a changed prop (React's
    // recommended pattern) rather than in an effect.
    const [lastHighlightSeq, setLastHighlightSeq] = useState<number | undefined>(highlight?.seq);
    if (highlight && highlight.seq !== lastHighlightSeq) {
        setLastHighlightSeq(highlight.seq);
        setTab('recent');
        setSearchQuery('');
    }
    // A call opened from an event or a link is shown in Recent, so it leaves any slice.
    // An effect, as the slice is the parent's state. Not for a highlight already there
    // when the list mounts: that one came with the page, before any slice was chosen.
    const firstHighlightSeq = useRef(highlight?.seq);
    useEffect(() => {
        if (highlight && highlight.seq !== firstHighlightSeq.current) onClearScope?.();
    }, [highlight, onClearScope]);

    // The target recording may not be in the live "Recent Activity" list — e.g.
    // an older tone-out whose recording has scrolled out of the recent window,
    // or after a page reload. In that case fetch it directly so we can pin it at
    // the top and scroll to it, making the tone-out link always work. setState
    // only happens in the async callback (never synchronously in the effect).
    useEffect(() => {
        if (!highlight) return;
        if (liveLogs.some(l => l.id === highlight.id)) return; // already rendered in Recent
        if (linkedLog?.id === highlight.id) return;            // already pinned
        const targetId = highlight.id;
        let cancelled = false;
        fetch(`/api/history/entry/${encodeURIComponent(targetId)}`)
            .then(res => (res.ok ? res.json() : null))
            .then((data: CallLog | null) => { if (!cancelled && data) setLinkedLog(data); })
            .catch(err => console.error('Failed to fetch linked recording:', err));
        return () => { cancelled = true; };
    }, [highlight, liveLogs, linkedLog]);

    // Only show the pinned recording while it is the active target and isn't
    // already present in the live list (avoids showing it twice).
    const showLinked = !!linkedLog && highlight?.id === linkedLog.id
        && !liveLogs.some(l => l.id === linkedLog.id);

    // Deleting a recording removes its audio file for good, so rows ask first. The target
    // is kept after the dialog closes so its text does not blank out during the fade.
    const [deleteTarget, setDeleteTarget] = useState<{ log: CallLog; proceed: () => void } | null>(null);
    const [deleteOpen, setDeleteOpen] = useState(false);
    const requestDelete = useCallback<RequestDelete>((log, proceed) => {
        setDeleteTarget({ log, proceed });
        setDeleteOpen(true);
    }, []);
    const confirmDelete = () => {
        setDeleteOpen(false);
        deleteTarget?.proceed();
    };

    // Search pages through the server. The box is debounced; clearing it hides the
    // results at once (searchResults keys off the live box value too).
    useEffect(() => {
        const q = searchQuery.trim();
        const timer = setTimeout(() => setDebouncedQuery(q), q ? 500 : 0);
        return () => clearTimeout(timer);
    }, [searchQuery]);
    // A slice pages through the server the same way, and a search narrows it.
    const search = useTransmissionPages(
        scope ? transmissionQuery({ ...scopeParams(scope), q: debouncedQuery })
            : debouncedQuery ? transmissionQuery({ q: debouncedQuery }) : null,
    );
    const searchResults = scope ? search.items : searchQuery.trim() && debouncedQuery ? search.items : null;
    const searchLoading = !!searchResults && search.status === 'loading' && search.items.length === 0;

    // Older history below the live window. The first "Load older" pins the current live
    // list as a snapshot, so rows that later scroll out of the live window (it keeps the
    // newest 100, or the CallListLength setting) stay put rather than leaving a gap above the older pages.
    const [olderAnchor, setOlderAnchor] = useState<{ until: string; snapshot: CallLog[] } | null>(null);
    const older = useTransmissionPages(
        olderAnchor ? transmissionQuery({ until: olderAnchor.until, ...filterParams(filter) }) : null,
    );
    const { loadMore: loadMoreOlder } = older;
    const loadOlder = useCallback(() => {
        if (olderAnchor) { loadMoreOlder(); return; }
        const oldest = liveLogs[liveLogs.length - 1];
        setOlderAnchor({ until: oldest?.timestamp ?? new Date().toISOString(), snapshot: liveLogs });
    }, [olderAnchor, loadMoreOlder, liveLogs]);

    // Stable identity, like handleFavoriteToggle: search-result rows are memoized too.
    const { remove: removeSearchRow } = search;
    const { remove: removeOlderRow } = older;
    const handleDelete = useCallback((id: string) => {
        removeSearchRow(id);
        removeOlderRow(id);
        setOlderAnchor(prev => prev && { ...prev, snapshot: prev.snapshot.filter(l => l.id !== id) });
        onDelete(id);
    }, [onDelete, removeSearchRow, removeOlderRow]);

    const recentLogs = useMemo(() => {
        const live = liveLogs.filter(l => matchesFilter(l, filter, toneOutIds));
        if (!olderAnchor) return live;
        const seen = new Set(live.map(l => l.id));
        const rest = [...olderAnchor.snapshot.filter(l => matchesFilter(l, filter, toneOutIds)), ...older.items]
            .filter(l => !seen.has(l.id) && !!seen.add(l.id));
        return [...live, ...rest];
    }, [liveLogs, filter, toneOutIds, olderAnchor, older.items]);

    // The history tree and a search still loading have no list to play through; playback keeps the last one.
    const searching = !!searchQuery.trim() || !!scope;
    const shownCalls = searching ? (searchResults && !searchLoading ? searchResults : null) : tab === 'recent' ? recentLogs : null;
    useEffect(() => { if (shownCalls) onCallsShown?.(shownCalls); }, [shownCalls, onCallsShown]);

    // Initial load of years
    useEffect(() => {
        fetch('/api/history/years')
            .then(res => res.json())
            .then(data => setYears(data))
            .catch(err => console.error("Failed to fetch years:", err));
    }, []);

    // Fetch PowerDMS config once on mount
    useEffect(() => {
        fetch('/api/powerdms/config')
            .then(res => res.json())
            .then(data => setPowerDmsDept(data.department ?? null))
            .catch(() => setPowerDmsDept(null));
    }, []);


    return (
        <HideIncompleteRadioIdsContext.Provider value={hideIncompleteRadioIds}>
        <AliasContext.Provider value={nameFor ?? null}>
        <HighlightContext.Provider value={highlight ?? null}>
        <DeleteContext.Provider value={requestDelete}>
        <PlayFromContext.Provider value={!searchResults && tab === 'browse' ? null : onPlayFrom ?? null}>
        <DenseContext.Provider value={denseMode}>
        <Box ref={panel} data-testid="transmission-log" sx={{ flex: 1, minHeight: 0, display: 'flex', flexDirection: 'column' }}>
            <Box sx={{
                p: dense ? 1 : 1.5, borderBottom: '1px solid', borderColor: 'surface.border', display: 'flex', gap: dense ? 1 : 1.25,
                ...(dense ? { flexDirection: { xs: 'column', lg: narrow ? 'column' : 'row' }, alignItems: { lg: narrow ? 'stretch' : 'center' } } : { flexDirection: 'column' }),
            }}>
                <TextField
                    fullWidth={!dense}
                    variant="outlined"
                    size="small"
                    placeholder={scope ? 'Search these calls…' : 'Search logs…'}
                    value={searchQuery}
                    onChange={(e) => setSearchQuery(e.target.value)}
                    onKeyDown={(e) => { if (e.key === 'Escape' && searchQuery) { e.stopPropagation(); setSearchQuery(''); } }}
                    slotProps={{
                        htmlInput: { 'aria-label': 'Search logs' },
                        input: {
                            startAdornment: (
                                <InputAdornment position="start">
                                    <Search sx={{ color: 'text.secondary' }} />
                                </InputAdornment>
                            ),
                            endAdornment: searchQuery ? (
                                <InputAdornment position="end">
                                    <IconButton size="small" edge="end" onClick={() => setSearchQuery('')} aria-label="Clear search" title="Clear search">
                                        <Close fontSize="small" />
                                    </IconButton>
                                </InputAdornment>
                            ) : undefined,
                        },
                    }}
                    sx={{
                        ...(dense ? { width: { xs: '100%', lg: narrow ? '100%' : 260 }, flexShrink: 0 } : {}),
                        '& .MuiOutlinedInput-root': {
                            bgcolor: 'surface.base',
                            '&.Mui-focused fieldset': { borderColor: 'primary.main' },
                            ...(dense ? { '& input': { py: 0.75, fontSize: '0.85rem' } } : {}),
                        },
                    }}
                />
                {!searchResults && (
                    <Box sx={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: 1, flexWrap: 'wrap', ...(dense ? { flex: 1, minWidth: 0 } : {}) }}>
                        <SegmentedControl<LogTab>
                            aria-label="Recording view"
                            size="small"
                            segments={[
                                { value: 'recent', label: 'Recent', icon: <HistoryIcon /> },
                                { value: 'favorites', label: 'Favorites', icon: <Star /> },
                                { value: 'browse', label: 'Browse', icon: <Folder /> },
                            ]}
                            value={tab}
                            onChange={setTab}
                        />
                        {tab !== 'browse' && (
                            <Box sx={{ display: 'flex', gap: 0.75, flexWrap: 'wrap', alignItems: 'center' }}>
                                {([
                                    { value: 'all', label: 'All' },
                                    { value: 'tones', label: 'Tone-outs', icon: <Campaign sx={{ fontSize: 15 }} /> },
                                    { value: 'emergencies', label: 'Emergencies', icon: <ReportProblem sx={{ fontSize: 15 }} /> },
                                ] as { value: LogFilter; label: string; icon?: React.ReactNode }[]).map(f => (
                                    <Chip
                                        key={f.value}
                                        label={f.label}
                                        icon={f.icon as React.ReactElement | undefined}
                                        size="small"
                                        variant={filter === f.value ? 'filled' : 'outlined'}
                                        color={filter === f.value ? 'info' : 'default'}
                                        onClick={() => setFilter(f.value)}
                                        sx={{ cursor: 'pointer' }}
                                    />
                                ))}
                                {aiEnabled && (
                                    <Chip
                                        label="Group by incident"
                                        icon={<Layers sx={{ fontSize: 15 }} />}
                                        size="small"
                                        variant={groupByIncident ? 'filled' : 'outlined'}
                                        color={groupByIncident ? 'primary' : 'default'}
                                        aria-pressed={groupByIncident}
                                        onClick={toggleGroupByIncident}
                                        sx={{ cursor: 'pointer' }}
                                    />
                                )}
                            </Box>
                        )}
                    </Box>
                )}
            </Box>

            {scope && (
                <Box role="status" sx={{
                    display: 'flex', alignItems: 'center', gap: 1, px: 1.5, py: 0.75,
                    borderBottom: '1px solid', borderColor: 'surface.border', bgcolor: 'surface.raised',
                }}>
                    <FilterAlt sx={{ fontSize: 18, color: 'info.main' }} />
                    <Typography variant="body2" sx={{ minWidth: 0, flex: 1 }} noWrap title={scope.label}>
                        <Box component="span" sx={{ color: 'text.secondary' }}>Showing </Box>{scope.label}
                    </Typography>
                    <Button size="small" onClick={onClearScope} startIcon={<Close fontSize="small" />} sx={{ flexShrink: 0 }}>
                        All calls
                    </Button>
                </Box>
            )}
            {denseMode === 'line' && (searchResults || tab !== 'browse') && (
                <Box aria-hidden sx={{
                    ...denseGrid, px: 1.5, py: 0.6, ...monoFont, fontSize: '0.6875rem', letterSpacing: '0.1em', color: 'text.disabled',
                    borderBottom: '1px solid', borderColor: 'surface.border',
                }}>
                    <span>TIME</span><span>CHANNEL</span><span>TRANSCRIPT</span><span style={{ textAlign: 'right' }}>DUR</span>
                </Box>
            )}
            <Box data-log-scroll sx={{ flexGrow: 1, minHeight: 0, overflowY: 'auto', ...logRowSkipping }}>
                {searchLoading && <Box sx={{ p: 2, textAlign: 'center' }}><CircularProgress size={20} /></Box>}

                {searchResults ? (
                    <List dense>
                        {searchResults.length === 0 && search.status === 'loaded' && (
                            scope && !debouncedQuery
                                ? <EmptyState icon={<Inbox />} title="No calls" hint="Nothing in this slice was found. It may have been deleted." />
                                : <EmptyState icon={<SearchOff />} title="No results found" hint="Try a different search term." />
                        )}
                        {(groupingActive ? groupCallLogs(searchResults, mergedSummaries) : searchResults.map(log => ({ kind: 'single' as const, log }))).map(entry =>
                            entry.kind === 'incident' ? (
                                <IncidentGroupCard key={entry.key} group={entry} playingId={playingId} onPlay={onPlay} onDelete={handleDelete} onFavoriteToggle={handleFavoriteToggle} />
                            ) : (
                                <LogItem key={entry.log.id} log={entry.log} playingId={playingId} onPlay={onPlay} onDelete={handleDelete} onFavoriteToggle={handleFavoriteToggle} />
                            ),
                        )}
                        {searchResults.length > 0 && (
                            <LoadMoreRow status={search.status} hasMore={search.hasMore} onLoadMore={search.loadMore} label="Load more results" />
                        )}
                    </List>
                ) : tab === 'recent' ? (
                    <List dense disablePadding>
                        {/* Linked Recording — a tone-out target that isn't in the recent list */}
                        {showLinked && linkedLog && (
                            <Box sx={{ ...rowBorder }}>
                                <Box sx={{ display: 'flex', alignItems: 'center', px: 2, py: 1, bgcolor: alpha(HIGHLIGHT, 0.06) }}>
                                    <LinkIcon sx={{ mr: 2, color: HIGHLIGHT, fontSize: 20 }} />
                                    <Typography sx={{ fontWeight: 'bold', color: HIGHLIGHT, fontSize: '0.9rem' }}>
                                        Linked Recording
                                    </Typography>
                                </Box>
                                <LogItem log={linkedLog} playingId={playingId} onPlay={onPlay} onDelete={onDelete} onFavoriteToggle={handleFavoriteToggle} />
                            </Box>
                        )}
                        {!loaded ? (
                            <Box sx={{ p: 2 }}><PanelSkeleton rows={6} rowHeight={44} /></Box>
                        ) : recentLogs.length === 0 && !olderAnchor && filter === 'all' ? (
                            <EmptyState icon={<Inbox />} title="No recent activity" hint="Live transmissions will appear here as they are received." />
                        ) : (
                            <>
                                {recentLogs.length === 0 && older.status !== 'loading' && (
                                    <EmptyState icon={<Inbox />} title="No recent activity" hint={olderAnchor ? 'No recordings match this filter.' : 'No recent recordings match this filter.'} />
                                )}
                                {(groupingActive ? groupCallLogs(recentLogs, mergedSummaries) : recentLogs.map(log => ({ kind: 'single' as const, log }))).map(entry =>
                                    entry.kind === 'incident' ? (
                                        <IncidentGroupCard key={entry.key} group={entry} playingId={playingId} onPlay={onPlay} onDelete={handleDelete} onFavoriteToggle={handleFavoriteToggle} />
                                    ) : (
                                        <LogItem key={entry.log.id} log={entry.log} playingId={playingId} onPlay={onPlay} onDelete={handleDelete} onFavoriteToggle={handleFavoriteToggle} />
                                    ),
                                )}
                                <LoadMoreRow
                                    status={olderAnchor ? older.status : 'idle'}
                                    hasMore={!olderAnchor || older.hasMore}
                                    onLoadMore={loadOlder}
                                    label="Load older recordings"
                                />
                            </>
                        )}
                    </List>
                ) : tab === 'favorites' ? (
                    <FavoritesList onCallsShown={onCallsShown} filter={filter} playingId={playingId} onPlay={onPlay} onDelete={onDelete} onFavoriteToggle={handleFavoriteToggle}
                        groupingActive={groupingActive} summaries={mergedSummaries} />
                ) : (
                    <>
                        <List dense component="nav">
                            {years.length === 0 ? (
                                <EmptyState icon={<Folder />} title="No archived recordings" hint="Older recordings are grouped by date here." />
                            ) : years.map(year => (
                                <YearNode key={year} year={year} powerDmsDept={powerDmsDept} playingId={playingId} onPlay={onPlay} onDelete={onDelete} onFavoriteToggle={handleFavoriteToggle} />
                            ))}
                        </List>
                    </>
                )}
            </Box>
            <ConfirmDialog
                open={deleteOpen}
                title="Delete recording?"
                confirmLabel="Delete"
                onConfirm={confirmDelete}
                onCancel={() => setDeleteOpen(false)}
            >
                {deleteTarget && (
                    <>
                        This permanently deletes the recording from <strong>{deleteTarget.log.alphaTag || `${deleteTarget.log.frequency.toFixed(3)} MHz`}</strong> ({formatLogTime(deleteTarget.log.timestamp)}) and its audio file. This cannot be undone.
                    </>
                )}
            </ConfirmDialog>
        </Box>
        </DenseContext.Provider>
        </PlayFromContext.Provider>
        </DeleteContext.Provider>
        </HighlightContext.Provider>
        </AliasContext.Provider>
        </HideIncompleteRadioIdsContext.Provider>
    );
};

// Fetched each time the Favorites tab opens (switching tabs unmounts it), one page at
// a time. The tone-out filter runs on the server so it covers every starred recording.
const FavoritesList = ({ filter, playingId, onPlay, onDelete, onFavoriteToggle, groupingActive, summaries, onCallsShown }: {
    onCallsShown?: (calls: readonly CallLog[]) => void;
    filter: LogFilter; groupingActive: boolean; summaries?: ReadonlyMap<string, IncidentSummary>;
} & LogNodeProps) => {
    const favorites = useTransmissionPages(transmissionQuery({ favorites: true, ...filterParams(filter) }));
    const { remove, items, status } = favorites;
    useEffect(() => { if (items.length > 0 || status === 'loaded') onCallsShown?.(items); }, [items, status, onCallsShown]);

    const handleDelete = useCallback((id: string) => {
        remove(id);
        onDelete(id);
    }, [remove, onDelete]);

    if (favorites.items.length === 0) {
        if (favorites.status === 'idle' || favorites.status === 'loading') {
            return <Box sx={{ p: 2 }}><PanelSkeleton rows={5} rowHeight={44} /></Box>;
        }
        if (favorites.status === 'error') {
            return <LoadMoreRow status="error" hasMore onLoadMore={favorites.loadMore} label="Load favorites" />;
        }
        if (filter === 'emergencies')
            return <EmptyState icon={<StarBorder />} title="No starred emergencies" hint="Starred recordings flagged as an emergency appear here." />;
        return filter === 'tones'
            ? <EmptyState icon={<StarBorder />} title="No starred tone-outs" hint="Starred recordings with a tone-out appear here." />
            : <EmptyState icon={<StarBorder />} title="No favorites yet" hint="Star a recording to add it here." />;
    }
    const entries = groupingActive
        ? groupCallLogs(favorites.items, summaries)
        : favorites.items.map(log => ({ kind: 'single' as const, log }));
    return (
        <List dense disablePadding>
            {entries.map(entry =>
                entry.kind === 'incident' ? (
                    <IncidentGroupCard key={entry.key} group={entry} playingId={playingId} onPlay={onPlay} onDelete={handleDelete} onFavoriteToggle={onFavoriteToggle} />
                ) : (
                    <LogItem key={entry.log.id} log={entry.log} playingId={playingId} onPlay={onPlay} onDelete={handleDelete} onFavoriteToggle={onFavoriteToggle} />
                ),
            )}
            <LoadMoreRow status={favorites.status} hasMore={favorites.hasMore} onLoadMore={favorites.loadMore} label="Load more favorites" />
        </List>
    );
};

/**
 * Footer for a paged list: a "load more" button, a spinner while a page loads, or a
 * retry after a failure. Renders nothing once the server says there is no more.
 */
const LoadMoreRow = ({ status, hasMore, onLoadMore, label }: { status: PageStatus; hasMore: boolean; onLoadMore: () => void; label: string }) => {
    if (status === 'loading') {
        return <Box sx={{ p: 1.5, textAlign: 'center' }}><CircularProgress size={18} aria-label="Loading" /></Box>;
    }
    if (status === 'error') {
        return (
            <Box sx={{ p: 1.5, display: 'flex', alignItems: 'center', justifyContent: 'center', gap: 1 }}>
                <Typography variant="body2" color="text.secondary">Couldn't load recordings.</Typography>
                <Button size="small" onClick={onLoadMore}>Retry</Button>
            </Box>
        );
    }
    if (!hasMore) return null;
    return (
        <Box sx={{ p: 1, textAlign: 'center' }}>
            <Button size="small" onClick={onLoadMore}>{label}</Button>
        </Box>
    );
};

// Memoized: the app re-renders on every scanner state update (up to 10 per
// second), and none of this panel's props change with those.
export default memo(TransmissionLog);
