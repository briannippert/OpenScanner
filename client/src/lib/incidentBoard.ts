import type { CallLog, Channel, IncidentCall, IncidentSummary } from '../types';
import { callTypeLabel, groupIncidents, groupOf, incidentCallFromLog, type CallGroup } from './callTypes';
import { mergeById } from './mergeById';

/** How long an incident stays on the board after its last call. */
export const BOARD_AGE_MS = 24 * 3_600_000;
/** An incident with no call for this long is taken to be cleared: many never say so. */
export const QUIET_MS = 20 * 60_000;
/** How long a new or changed incident stays highlighted. */
export const FLASH_MS = 30_000;

/** One incident, described by its AI summary and, for anything that leaves out, its newest call that says so. */
export interface BoardIncident {
  id: string;
  callType?: string | null;
  service?: string | null;
  /** The last status heard; see `shownStatus` for the one to show. */
  status?: string | null;
  headline: string;
  summary: string;
  location: string;
  /** From the address the geocoder found; empty without one. */
  town: string;
  units: string[];
  aiSummary?: IncidentSummary | null;
  /** Oldest first, never empty. */
  calls: IncidentCall[];
  /** When the newest call was made (ms since epoch). */
  last: number;
}

/* ------------------------------------------------------------------ incidents */

const STATES = new Set([
  'NEW HAMPSHIRE', 'MASSACHUSETTS', 'MAINE', 'VERMONT',
  ...('AL AK AZ AR CA CO CT DE DC FL GA HI ID IL IN IA KS KY LA ME MD MA MI MN MS MO MT NE NV NH NJ NM NY NC ND '
    + 'OH OK OR PA RI SC SD TN TX UT VT VA WA WV WI WY').split(' '),
]);

/** Splits a geocoded address, "55 BUTLER ST, SALEM, NH, 03079", into street and town. Without a town it is all street. */
export function splitAddress(address: string): { street: string; town: string } {
  const parts = address.split(',').map(p => p.trim());
  if (parts.length > 1 && /^[\d-]*$/.test(parts[parts.length - 1])) parts.pop(); // the ZIP code
  const state = parts.pop() ?? '';
  const town = parts.pop();
  if (!town || !STATES.has(state.toUpperCase()) || /county$/i.test(town)) return { street: address, town: '' };
  return {
    street: parts.join(', '),
    town: town.toLowerCase().split(/\s+/).map(w => w.charAt(0).toUpperCase() + w.slice(1)).join(' '),
  };
}

const parse = (iso?: string | null) => Date.parse(iso ?? '') || 0;

export function buildIncidents(calls: IncidentCall[], summaries: ReadonlyMap<string, IncidentSummary>): BoardIncident[] {
  return groupIncidents(calls).map(g => {
    const newest = <T>(pick: (c: IncidentCall) => T | null | undefined): T | undefined => {
      for (const c of g.calls) {
        const v = pick(c);
        if (v) return v;
      }
      return undefined;
    };
    const s = summaries.get(g.id);
    // A summary is made some time after the last call, so a call since then has the newer status.
    const since = g.calls.find(c => c.incidentStatus && parse(c.timestamp) > parse(s?.updatedAt));
    return {
      id: g.id,
      callType: s?.callType || newest(c => c.callType),
      service: newest(c => c.service),
      status: since?.incidentStatus || s?.status || newest(c => c.incidentStatus),
      headline: s?.headline?.trim() ?? '',
      summary: s?.summary?.trim() || newest(c => c.summary?.trim()) || '',
      location: newest(c => c.matchedAddress || c.address || c.placeName) ?? '',
      town: newest(c => c.matchedAddress && splitAddress(c.matchedAddress).town) ?? '',
      units: s?.units ?? [],
      aiSummary: s,
      calls: [...g.calls].reverse(),
      last: parse(g.calls[0].timestamp),
    };
  });
}

/** Whether an incident is cleared or has gone quiet. */
export const isOver = (inc: BoardIncident, now: number) => inc.status === 'cleared' || now - inc.last >= QUIET_MS;

/** The status to show: cleared once an incident is over, whatever was last heard. */
export const shownStatus = (inc: BoardIncident, now: number) => (isOver(inc, now) ? 'cleared' : inc.status || '');

/** Whether an incident had a fire tone-out or a radio emergency. */
export const isUrgent = (inc: BoardIncident, toneOutIds?: ReadonlySet<string>) =>
  inc.calls.some(c => !!c.detectedTone || toneOutIds?.has(c.id));

/** One call that the AI could not place, name or give a status: often only chatter. */
export const isVague = (inc: BoardIncident, toneOutIds?: ReadonlySet<string>) =>
  inc.calls.length === 1 && (!inc.callType || inc.callType === 'other') && !inc.location && !inc.status
  && !isUrgent(inc, toneOutIds);

/** What happened, in a line. Some headlines only repeat the call type; then the summary says more. */
export function describeIncident(inc: BoardIncident): string {
  const type = (inc.callType ?? '').replace(/_/g, ' ');
  return inc.summary && (!inc.headline || inc.headline.toLowerCase() === type) ? inc.summary : inc.headline;
}

/**
 * The town each channel's calls are taken to be in, by channel name. Channels that cover several
 * are left out: those listing more than one, and those whose located incidents are more often elsewhere.
 */
export function channelTowns(channels: readonly Channel[], incidents: readonly BoardIncident[]): Map<string, string> {
  const towns = new Map<string, string>();
  for (const c of channels) {
    const city = c.city?.trim();
    if (city && c.alphaTag && !city.includes('/')) towns.set(c.alphaTag, city);
  }
  const score = new Map<string, number>();
  for (const inc of incidents) {
    if (!inc.town) continue;
    for (const tag of new Set(inc.calls.map(c => c.alphaTag))) {
      const here = towns.get(tag)?.toLowerCase() === inc.town.toLowerCase();
      score.set(tag, (score.get(tag) ?? 0) + (here ? 1 : -1));
    }
  }
  for (const [tag, n] of score) if (n < 0) towns.delete(tag);
  return towns;
}

/** An incident's town, and whether that is only a guess from its channel. */
export function townOf(inc: BoardIncident, towns: ReadonlyMap<string, string>): { town: string; guess: boolean } {
  if (inc.town) return { town: inc.town, guess: false };
  const town = inc.calls.map(c => towns.get(c.alphaTag)).find(Boolean) ?? '';
  return { town, guess: !!town };
}

export interface BoardFilter {
  group: CallGroup | 'all';
  hideCleared: boolean;
  hideVague: boolean;
}

export const passesFilter = (inc: BoardIncident, f: BoardFilter, now: number, toneOutIds?: ReadonlySet<string>) =>
  (f.group === 'all' || groupOf(inc.callType) === f.group)
  && !(f.hideCleared && isOver(inc, now)) && !(f.hideVague && isVague(inc, toneOutIds));

/** How long ago something was, in a few characters. */
export function shortAge(ms: number): string {
  if (ms < 60_000) return 'now';
  return ms < 3_600_000 ? `${Math.floor(ms / 60_000)}m` : `${Math.floor(ms / 3_600_000)}h`;
}

/* ------------------------------------------------------------------ live state */

export interface BoardState {
  /** The last day has been loaded, so changes from now on are news. */
  loaded: boolean;
  now: number;
  calls: IncidentCall[];
  summaries: ReadonlyMap<string, IncidentSummary>;
  /** Calls that changed since the current load began, and so are newer than its answer; null for only chatter. */
  live: ReadonlyMap<string, IncidentCall | null>;
  incidents: BoardIncident[];
  openId: string | null;
  /** Each incident's status when last listed. */
  known: ReadonlyMap<string, string>;
  /** When an incident was last news. */
  changed: ReadonlyMap<string, number>;
  unread: ReadonlySet<string>;
  /** Opened, so no longer urgent. */
  read: ReadonlySet<string>;
}

export type BoardAction =
  | { type: 'loading' }
  | { type: 'loaded'; calls: IncidentCall[]; now: number }
  | { type: 'log'; log: CallLog; now: number }
  | { type: 'summary'; summary: IncidentSummary; now: number }
  | { type: 'tick'; now: number }
  | { type: 'open'; id: string | null }
  | { type: 'seen' };

export const emptyBoard = (now: number): BoardState => ({
  loaded: false, now, calls: [], summaries: new Map(), live: new Map(), incidents: [], openId: null,
  known: new Map(), changed: new Map(), unread: new Set(), read: new Set(),
});

function withSummary(to: Map<string, IncidentSummary>, s: IncidentSummary) {
  const old = to.get(s.incidentId);
  if (!old || parse(s.updatedAt) >= parse(old.updatedAt)) to.set(s.incidentId, s);
}

/** Lists the incidents again, forgets those that ended a day ago, and notes what is new. */
function rebuild(s: BoardState): BoardState {
  const all = buildIncidents(s.calls, s.summaries);
  const incidents = all.filter(i => s.now - i.last <= BOARD_AGE_MS);
  const ids = new Set(incidents.map(i => i.id));
  const kept = <T,>(m: ReadonlyMap<string, T>) => new Map([...m].filter(([id]) => ids.has(id)));

  const changed = kept(s.changed);
  const unread = new Set([...s.unread].filter(id => ids.has(id)));
  for (const inc of incidents) {
    if (!s.loaded || s.known.get(inc.id) === (inc.status ?? '')) continue;
    changed.set(inc.id, s.now);
    if (inc.id !== s.openId) unread.add(inc.id);
  }
  return {
    ...s, incidents, changed, unread,
    calls: incidents.length === all.length ? s.calls : incidents.flatMap(i => i.calls),
    summaries: s.loaded ? kept(s.summaries) : s.summaries,
    openId: s.openId && ids.has(s.openId) ? s.openId : null,
    known: new Map(incidents.map(i => [i.id, i.status ?? ''])),
    read: new Set([...s.read].filter(id => ids.has(id))),
  };
}

export function boardReducer(s: BoardState, a: BoardAction): BoardState {
  switch (a.type) {
    case 'loading':
      return { ...s, live: new Map() };
    case 'loaded': {
      const summaries = new Map(s.summaries);
      for (const c of a.calls) if (c.incidentSummary) withSummary(summaries, c.incidentSummary);
      const live = [...s.live.values()].filter(c => c !== null);
      const calls = mergeById(live, a.calls.filter(c => s.live.get(c.id) !== null));
      return { ...rebuild({ ...s, now: a.now, calls, summaries }), loaded: true };
    }
    case 'log': {
      const call = incidentCallFromLog(a.log);
      const old = s.calls.find(c => c.id === a.log.id);
      // Not analyzed yet, or never an incident. A call analyzed again may turn out to be only chatter.
      if (!call && (!old || !a.log.insight)) return s;
      const rest = s.calls.filter(c => c !== old);
      return rebuild({
        ...s, now: a.now, live: new Map(s.live).set(a.log.id, call), calls: call ? [call, ...rest] : rest,
      });
    }
    case 'summary': {
      if (!a.summary.incidentId) return s;
      const summaries = new Map(s.summaries);
      withSummary(summaries, a.summary);
      return rebuild({ ...s, now: a.now, summaries });
    }
    case 'tick':
      // The incidents only change once one is a day old.
      return s.incidents.some(i => a.now - i.last > BOARD_AGE_MS) ? rebuild({ ...s, now: a.now }) : { ...s, now: a.now };
    case 'open': {
      if (!a.id) return { ...s, openId: null };
      const changed = new Map(s.changed);
      const unread = new Set(s.unread);
      changed.delete(a.id);
      unread.delete(a.id);
      return { ...s, openId: a.id, changed, unread, read: new Set(s.read).add(a.id) };
    }
    case 'seen':
      return { ...s, changed: new Map(), unread: new Set(), read: new Set(s.incidents.map(i => i.id)) };
  }
}

/** What the player calls one of an incident's calls. */
export const incidentCallLabel = (call: IncidentCall) =>
  `${callTypeLabel(call.callType)} · ${call.alphaTag || `${call.frequency.toFixed(4)} MHz`}`;

/** The channels an incident was heard on, the latest first. */
export const incidentChannels = (inc: BoardIncident): string[] =>
  [...new Set(inc.calls.map(c => c.alphaTag || `${c.frequency.toFixed(4)} MHz`).reverse())];
