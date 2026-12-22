import { createContext } from 'react';
import type { CallLog } from '../../types';
import { type NameFor } from '../../lib/aliasLabels';
import { status } from '../../theme/tokens';

export type LogTab = 'recent' | 'favorites' | 'browse';
export type LogFilter = 'all' | 'tones' | 'emergencies';

// A recording counts as a "tone-out" if it detected a tone itself, or if a fire
// tone-out event links to it (events carry the transmissionId of their recording).
// An emergency (detectedTone EMRG) is its own filter, not a tone-out.
export const matchesFilter = (log: CallLog, filter: LogFilter, toneOutIds?: Set<string>): boolean => {
    if (filter === 'tones') return (!!log.detectedTone && log.detectedTone !== 'EMRG') || (!!toneOutIds && toneOutIds.has(log.id));
    if (filter === 'emergencies') return log.detectedTone === 'EMRG';
    return true;
};

/** Server-side query flags for a filter (the API mirrors {@link matchesFilter}). */
export const filterParams = (filter: LogFilter) => ({
    tones: filter === 'tones',
    emergencies: filter === 'emergencies',
});

export const monoFont = { fontFamily: '"Roboto Mono", ui-monospace, monospace' };
export const GOLD = '#f5c542';
export const HIGHLIGHT = status.warn;

// Single indent scale for the history tree (collapses on small screens).
export const indent = (depth: number) => ({ pl: { xs: Math.min(depth, 2) * 2, sm: depth * 2 } });
export const rowBorder = { borderBottom: '1px solid', borderColor: 'surface.border' } as const;

export interface LogNodeProps {
    playingId: string | null;
    onPlay: (id: string, path: string, duration?: number, label?: string) => void;
    onDelete: (id: string) => void;
    onFavoriteToggle: () => void;
}

/** A request to scroll to and flash a specific log. `seq` bumps on every request
 *  so re-clicking the same event re-triggers the effect. */
export interface HighlightRequest {
    id: string;
    seq: number;
}

export const HighlightContext = createContext<HighlightRequest | null>(null);
/** Per-channel SRC/TG display-name resolver, provided to the deeply-nested rows. */
export const AliasContext = createContext<NameFor | null>(null);
export const HideIncompleteRadioIdsContext = createContext(false);
/**
 * Asks the panel to confirm deleting a recording, then runs `proceed`. One dialog for the
 * whole panel, reached through context, so each row stays as light as it was.
 */
export type RequestDelete = (log: CallLog, proceed: () => void) => void;
export const DeleteContext = createContext<RequestDelete | null>(null);
/** Plays a call and every later one in the list. Null where the list isn't one to play through (the history tree). */
export const PlayFromContext = createContext<((log: CallLog) => void) | null>(null);
/**
 * Ops layout rows: 'line' is one dense line with Play shown and the other buttons on hover; 'touch' (no hover or a
 * narrow window, e.g. a phone) is stacked, with Play and a menu always shown; false is the classic row.
 */
export type DenseMode = false | 'line' | 'touch';
export const DenseContext = createContext<DenseMode>(false);

/**
 * Dense row columns: time · channel · transcript (with inline SRC→TG) · duration.
 * The last column fits Play and the four buttons that replace the duration on hover.
 * The time column fits the longest label, a past date such as "12/20 02:03 PM".
 */
const DENSE_COLS = {
    sm: '104px minmax(0, 110px) minmax(0, 1fr) 120px',
    md: '104px minmax(0, 148px) minmax(0, 1fr) 120px',
    xl: '104px minmax(0, 168px) minmax(0, 1fr) 120px',
};
// Baseline alignment: a long transcript wraps onto more lines, and the time, channel and
// duration stay level with its first line.
export const denseGrid = {
    display: 'grid', gridTemplateColumns: DENSE_COLS, columnGap: 1.5, alignItems: 'baseline',
} as const;


/** "today 14:03:22" style label for a recording, in the viewer's time zone. */
export const formatLogTime = (timestamp: string): string => {
    const d = new Date(timestamp.endsWith('Z') ? timestamp : timestamp + 'Z');
    const isToday = d.toDateString() === new Date().toDateString();
    return isToday
        ? d.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit', second: '2-digit' })
        : `${d.toLocaleDateString([], { month: '2-digit', day: '2-digit' })} ${d.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })}`;
};

/** Set on the scrolling list to have every row laid out, in view or not. */
export const LAY_OUT_ALL = 'data-lay-out-all';

/** For the scrolling list: the browser skips styling, laying out and painting rows that are out of view. */
export const logRowSkipping = {
    '& [data-log-row]': { contentVisibility: 'auto', containIntrinsicSize: 'auto 44px' },
    [`&[${LAY_OUT_ALL}] [data-log-row]`]: { contentVisibility: 'visible' },
} as const;
