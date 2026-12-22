/** Data helpers for the Ops dashboard layout. */
import { useEffect, useMemo, useState } from 'react';
import type { CallLog, Channel, ParallelChannelState, ScannerState, SdrDeviceState } from '../../types';
import { sameFrequency } from '../../lib/frequency';
import type { TransmissionStats } from '../../lib/stats';
import type { ActivityBucket } from '../../lib/activityGrid';
import { apiJson } from '../common/apiBase';

/** Categorical colors for a channel's stripe. */
const PALETTE = ['#38BDF8', '#F97316', '#F59E0B', '#A78BFA', '#2EE58B', '#F472B6', '#94A3B8', '#FACC15', '#2DD4BF', '#FB7185'];

/** A stable color per channel name, so a channel looks the same in every panel. */
export function channelColor(alphaTag: string): string {
  let h = 0;
  for (let i = 0; i < alphaTag.length; i++) h = (h * 31 + alphaTag.charCodeAt(i)) >>> 0;
  return PALETTE[h % PALETTE.length];
}

export type ChannelService = 'pd' | 'fire' | 'ems' | 'ops';

export const SERVICE_COLOR: Record<ChannelService, string> = {
  pd: '#60A5FA',
  fire: '#EF4444',
  ems: '#2DD4BF',
  ops: '#F59E0B',
};

/** Infers a channel's public-safety service bucket from its tags/description for filtering and accents. */
export function channelService(ch: Pick<Channel, 'alphaTag' | 'description' | 'type' | 'tag'>): ChannelService {
  const hay = `${ch.alphaTag} ${ch.description} ${ch.type} ${ch.tag}`.toLowerCase();
  if (/\b(ems|medic|ambulance|rescue|hospital|paramedic)\b/.test(hay)) return 'ems';
  if (/\b(fire|fd|fireground|tac|engine|ladder|squad)\b/.test(hay)) return 'fire';
  if (/\b(pd|police|sheriff|law|trooper|patrol|mutual|swat|dispatch)\b/.test(hay)) return 'pd';
  return 'ops';
}

const parse = (iso: string) => new Date(iso.endsWith('Z') || /[+-]\d\d:\d\d$/.test(iso) ? iso : `${iso}Z`);

/** "now", "45s", "12m", "3h", "2d"; "—" when never heard. */
export function ago(iso: string | undefined, now = Date.now()): string {
  if (!iso) return '—';
  const s = Math.max(0, (now - parse(iso).getTime()) / 1000);
  if (s < 10) return 'now';
  if (s < 60) return `${Math.round(s)}s`;
  if (s < 3600) return `${Math.round(s / 60)}m`;
  if (s < 86400) return `${Math.round(s / 3600)}h`;
  return `${Math.round(s / 86400)}d`;
}

export const modeLabel = (mode?: string) => {
  const m = (mode ?? '').toUpperCase();
  return m === 'NFM' ? 'FM' : m;
};

/** A parallel channel's level is in dB (about -60 to -10); show it as 0-100 like the classic meters. */
export const dbToPercent = (db: number) => ((Math.max(-60, Math.min(-10, db)) + 60) / 50) * 100;

export interface ChannelActivity {
  channel: Channel;
  live?: ParallelChannelState;
  active: boolean;
  signal: number;
  held: boolean;
  lastHeard?: string;
  /** Calls in the last 24h (from the stats), or in the live log until those load. */
  count: number;
}

const later = (a: string | undefined, b: string | null | undefined) =>
  !b ? a : !a ? b : parse(b).getTime() > parse(a).getTime() ? b : a;

/**
 * Each configured channel with its live parallel-scan state, last call and 24h count.
 * The history part changes only with the log or the stats; the live part (cheap) with
 * every scanner update.
 */
export function useChannelActivity(
  channels: Channel[], state: ScannerState, callLog: CallLog[], manualHold: number | undefined, stats: TransmissionStats | null,
): ChannelActivity[] {
  const history = useMemo(() => channels.map(channel => {
    const calls = callLog.filter(c => sameFrequency(c.frequency, channel.frequency));
    const fromLog = calls.reduce<string | undefined>((a, c) => later(a, c.timestamp), undefined);
    const stat = stats?.channels.find(c => c.alphaTag === channel.alphaTag && sameFrequency(c.frequency, channel.frequency));
    return {
      lastHeard: later(fromLog, stat?.lastHeard),
      // Once the stats are in, a channel they leave out had no calls in the window.
      count: stats ? stat?.count ?? 0 : calls.length,
    };
  }), [channels, callLog, stats]);

  const { parallelChannels, status, currentFrequency, signalStrength } = state;
  return useMemo(() => {
    // A held channel reports reception as MONITORING rather than RECEIVING.
    const receiving = status === 'RECEIVING' || status === 'MONITORING';
    return channels.map((channel, i) => {
      const live = parallelChannels?.find(p => sameFrequency(p.channel.frequency, channel.frequency));
      const single = !parallelChannels?.length && receiving && sameFrequency(currentFrequency, channel.frequency);
      return {
        channel, live,
        active: !!live?.isActive || single,
        signal: live ? (live.isActive ? dbToPercent(live.signalStrength) : 0) : single ? signalStrength : 0,
        held: sameFrequency(manualHold, channel.frequency),
        ...history[i],
      };
    });
  }, [channels, history, parallelChannels, status, currentFrequency, signalStrength, manualHold]);
}

const HOUR = 3_600_000;

/**
 * The API leaves out hours with no calls; fill them in so there is one bucket for each of the
 * last 24 hours, the last being the current hour.
 */
export function last24Hours(buckets: ActivityBucket[], now = Date.now()): ActivityBucket[] {
  const counts = new Map(buckets.map(b => [Math.floor(parse(b.hour).getTime() / HOUR), b.count]));
  const current = Math.floor(now / HOUR);
  return Array.from({ length: 24 }, (_, i) => {
    const h = current - 23 + i;
    return { hour: new Date(h * HOUR).toISOString(), count: counts.get(h) ?? 0 };
  });
}

export interface SystemStats {
  cpuPercent: number;
  memPercent: number;
  tempCelsius?: number | null;
  transcription: { queued: number; workers: number };
}

const REFRESH_MS = 30_000;

/** The last 24h of stats and hourly activity, and a host snapshot; refreshed every 30s while the page is visible. */
export function useInsights() {
  const [stats, setStats] = useState<TransmissionStats | null>(null);
  const [activity, setActivity] = useState<ActivityBucket[]>([]);
  const [sys, setSys] = useState<SystemStats | null>(null);
  useEffect(() => {
    let alive = true;
    let loadedAt = 0;
    const load = async () => {
      loadedAt = Date.now();
      const [s, a, y] = await Promise.all([
        apiJson<TransmissionStats>('/api/history/stats?days=1&top=500'),
        apiJson<ActivityBucket[]>('/api/history/activity?days=1'),
        apiJson<SystemStats>('/api/system/stats'),
      ]);
      if (!alive) return;
      if (s) setStats(s);
      if (a) setActivity(last24Hours(a));
      if (y) setSys(y);
    };
    load();
    const refresh = () => {
      if (document.visibilityState !== 'hidden' && Date.now() - loadedAt >= REFRESH_MS) void load();
    };
    const t = setInterval(refresh, REFRESH_MS);
    document.addEventListener('visibilitychange', refresh);
    return () => { alive = false; clearInterval(t); document.removeEventListener('visibilitychange', refresh); };
  }, []);
  return { stats, activity, sys };
}

export type { SdrDeviceState };
