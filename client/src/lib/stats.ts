/** Headline totals for a window. */
export interface StatsSummary {
  transmissions: number;
  airtimeSeconds: number;
  longestSeconds: number;
  transcribed: number;
  toneOuts: number;
  /** Newer servers only, like the other optional fields. */
  emergencies?: number;
  activeChannels: number;
  activeTalkgroups?: number;
  activeRadios?: number;
  incidents?: number;
}

/** Activity in one UTC hour. */
export interface StatsHour { hour: string; count: number; airtimeSeconds: number }

/** Response of GET /api/history/stats. The fields after `tones` come only with `detail=true`. */
export interface TransmissionStats {
  days: number;
  /** Window bounds, UTC ISO 8601. */
  from?: string;
  to?: string;
  summary: StatsSummary;
  channels: { alphaTag: string; frequency: number; count: number; airtimeSeconds: number; lastHeard?: string | null }[];
  talkgroups: RadioIdStat[];
  sources: RadioIdStat[];
  tones: { name: string; count: number }[];
  previous?: StatsSummary | null;
  series?: StatsHour[];
  previousSeries?: StatsHour[];
  channelSeries?: { alphaTag: string; frequency: number; hour: string; count: number }[];
  durations?: { minSeconds: number; maxSeconds: number | null; count: number }[];
  services?: { name: string; count: number }[];
  callTypes?: { name: string; count: number }[];
}

export interface RadioIdStat {
  alphaTag: string;
  frequency: number;
  id: number;
  count: number;
  airtimeSeconds: number;
}

/** A duration for a stat tile or bar label: 42s, 4m 05s, 3h 12m, 2d 4h. */
export function formatDuration(totalSeconds: number): string {
  const s = Math.max(0, Math.round(totalSeconds));
  if (s < 60) return `${s}s`;
  const m = Math.floor(s / 60);
  if (m < 60) return `${m}m ${String(s % 60).padStart(2, '0')}s`;
  const h = Math.floor(m / 60);
  if (h < 24) return `${h}h ${String(m % 60).padStart(2, '0')}m`;
  return `${Math.floor(h / 24)}d ${h % 24}h`;
}

/** Compact count for a stat tile: 1,284 in full, then 12.9K, 1.2M. */
export function formatCount(n: number): string {
  if (n < 10_000) return Math.round(n).toLocaleString('en-US');
  if (n < 1_000_000) return `${(n / 1000).toFixed(n < 100_000 ? 1 : 0)}K`;
  return `${(n / 1_000_000).toFixed(1)}M`;
}

/** Whether a window is charted by the hour (two days or less) rather than by the day. */
export const isHourly = (from: Date, to: Date): boolean => to.getTime() - from.getTime() <= 2 * 86_400_000;

/**
 * Evenly spaced local slots covering [from, to): one per local hour for a window of
 * two days or less, one per local day otherwise. The first and last slots are usually
 * partial, because a window is measured back from now; dropping them would make the
 * chart add up to less than the totals shown beside it.
 */
export function makeSlots(from: Date, to: Date): Date[] {
  const hourly = isHourly(from, to);
  const slotStart = (d: Date) => hourly
    ? new Date(d.getFullYear(), d.getMonth(), d.getDate(), d.getHours())
    : new Date(d.getFullYear(), d.getMonth(), d.getDate());
  const next = (d: Date) => hourly
    ? new Date(d.getFullYear(), d.getMonth(), d.getDate(), d.getHours() + 1)
    : new Date(d.getFullYear(), d.getMonth(), d.getDate() + 1);
  const slots: Date[] = [];
  // `to` is exclusive: a window ending exactly on a boundary gets no empty last slot.
  for (let d = slotStart(from); d < to && slots.length < 10_000; d = next(d)) slots.push(d);
  return slots;
}

/**
 * Adds up hourly UTC buckets into the slots from {@link makeSlots}, keeping a zero for
 * every empty slot so quiet periods show as gaps rather than vanishing. `shiftMs` moves
 * every bucket first: the previous window, shifted by the window's length, lines up
 * slot for slot with the current one. Buckets outside the slots are dropped.
 */
export function binHours<T extends { hour: string }>(
  slots: Date[], buckets: readonly T[], value: (b: T) => number, shiftMs = 0,
): number[] {
  const out = slots.map(() => 0);
  if (slots.length === 0) return out;
  const starts = slots.map(s => s.getTime());
  const n = starts.length;
  // The last slot ends one slot length after it starts (a day across DST is close enough).
  const end = n > 1 ? 2 * starts[n - 1] - starts[n - 2] : starts[0] + 3_600_000;
  for (const b of buckets) {
    const t = Date.parse(b.hour) + shiftMs;
    const v = value(b);
    if (isNaN(t) || !(v > 0) || t < starts[0] || t >= end) continue;
    // The last slot starting at or before t.
    let lo = 0, hi = n - 1;
    while (lo < hi) {
      const mid = (lo + hi + 1) >> 1;
      if (starts[mid] <= t) lo = mid; else hi = mid - 1;
    }
    out[lo] += v;
  }
  return out;
}

/**
 * The change from `previous` to `current` as a whole percentage, or null when there is
 * nothing to compare with (no previous figure, or it was zero).
 */
export function percentChange(current: number, previous: number | null | undefined): number | null {
  if (previous == null || !(previous > 0)) return null;
  return Math.round(((current - previous) / previous) * 100);
}

/** A label for a length bucket: "Under 5s", "5–15s", "30s–1m", "1–2m", "2m+". */
export function durationBucketLabel(minSeconds: number, maxSeconds: number | null): string {
  const short = (s: number) => (s >= 60 && s % 60 === 0 ? `${s / 60}m` : `${s}s`);
  if (maxSeconds == null) return `${short(minSeconds)}+`;
  if (minSeconds === 0) return `Under ${short(maxSeconds)}`;
  const a = short(minSeconds), b = short(maxSeconds);
  // One unit when both share it: "5–15s", "1–2m".
  return a.slice(-1) === b.slice(-1) ? `${a.slice(0, -1)}–${b}` : `${a}–${b}`;
}

/** A round axis maximum at or above `max`: 1, 2, 5 × a power of ten. */
export function niceMax(max: number): number {
  if (max <= 0) return 1;
  const pow = Math.pow(10, Math.floor(Math.log10(max)));
  const f = max / pow;
  return (f <= 1 ? 1 : f <= 2 ? 2 : f <= 5 ? 5 : 10) * pow;
}
