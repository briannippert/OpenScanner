/**
 * A slice of the call list that another page asks for, such as "every call on
 * County Fire in the last 7 days" from the Statistics page. It travels in the URL
 * (`/?channel=County+Fire&frequency=154.43&since=…&until=…&scope=…`), so the link
 * survives a reload and the browser's back button returns to where it came from.
 */
export interface CallScope {
  /** What the slice is, for the banner above the list: "County Fire · last 7 days". */
  label: string;
  channel?: string;
  frequency?: number;
  talkgroup?: number;
  source?: number;
  /** Window bounds, UTC ISO 8601. */
  since?: string;
  until?: string;
}

const KEYS = ['channel', 'frequency', 'talkgroup', 'source', 'since', 'until'] as const;

/** The query string (with its leading "?") that opens the call list on this slice. */
export function scopeToSearch(scope: CallScope): string {
  const qs = new URLSearchParams();
  qs.set('scope', scope.label);
  for (const key of KEYS) {
    const value = scope[key];
    if (value !== undefined && value !== '') qs.set(key, String(value));
  }
  return `?${qs.toString()}`;
}

/** The slice named in the current URL, or null when there is none. */
export function scopeFromUrl(search: string = window.location.search): CallScope | null {
  const qs = new URLSearchParams(search);
  const label = qs.get('scope');
  if (!label) return null;
  const num = (key: string) => {
    const raw = qs.get(key);
    const n = raw === null || raw === '' ? NaN : Number(raw);
    return Number.isFinite(n) ? n : undefined;
  };
  const scope: CallScope = {
    label,
    channel: qs.get('channel') || undefined,
    frequency: num('frequency'),
    talkgroup: num('talkgroup'),
    source: num('source'),
    since: qs.get('since') || undefined,
    until: qs.get('until') || undefined,
  };
  // A scope that filters nothing is a broken link, not "every call".
  return scope.channel || scope.frequency !== undefined || scope.talkgroup !== undefined || scope.source !== undefined ? scope : null;
}

/** Drops the slice from the URL, keeping anything else in it. */
export function clearScopeFromUrl(): void {
  const url = new URL(window.location.href);
  if (!url.searchParams.has('scope')) return;
  for (const key of ['scope', ...KEYS]) url.searchParams.delete(key);
  window.history.replaceState(window.history.state, '', `${url.pathname}${url.search}${url.hash}`);
}

/** The `/api/transmissions` filters for a slice. */
export const scopeParams = (scope: CallScope) => ({
  channel: scope.channel,
  frequency: scope.frequency,
  talkgroup: scope.talkgroup,
  source: scope.source,
  since: scope.since,
  until: scope.until,
});
