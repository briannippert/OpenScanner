/** Data helpers for the Ops dashboard layout. */
import { useEffect, useMemo, useState } from 'react';
import type { CallLog, Channel, ParallelChannelState, ScannerState, SdrDeviceState } from '../../types';
import { sameFrequency } from '../../lib/frequency';
import type { TransmissionStats } from '../../lib/stats';
import type { ActivityBucket } from '../../lib/activityGrid';
import { apiJson } from '../common/apiBase';

/** Categorical colors for a channel's stripe. */
const PALETTE = ['#3bc9ff', '#ff7a59', '#ffb638', '#c084fc', '#39ff88', '#f472b6', '#94a3b8', '#facc15', '#2dd4bf', '#fb7185'];

/** A stable color per channel name, so a channel looks the same in every panel. */
export function channelColor(alphaTag: string): string {
  let h = 0;
  for (let i = 0; i < alphaTag.length; i++) h = (h * 31 + alphaTag.charCodeAt(i)) >>> 0;
  return PALETTE[h % PALETTE.length];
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

/** Each configured channel with its live parallel-scan state, last call and 24h count. */
export function useChannelActivity(
  channels: Channel[], state: ScannerState, callLog: CallLog[], manualHold: number | undefined, stats: TransmissionStats | null,
): ChannelActivity[] {
  return useMemo(() => channels.map(channel => {
    const live = state.parallelChannels?.find(p => sameFrequency(p.channel.frequency, channel.frequency));
    const calls = callLog.filter(c => sameFrequency(c.frequency, channel.frequency));
    const lastHeard = calls.reduce<string | undefined>((a, c) => (!a || c.timestamp > a ? c.timestamp : a), undefined);
    const single = !state.parallelChannels?.length && state.status === 'RECEIVING' && sameFrequency(state.currentFrequency, channel.frequency);
    const stat = stats?.channels.find(c => c.alphaTag === channel.alphaTag && sameFrequency(c.frequency, channel.frequency));
    return {
      channel, live,
      active: !!live?.isActive || single,
      signal: live ? (live.isActive ? dbToPercent(live.signalStrength) : 0) : single ? state.signalStrength : 0,
      held: sameFrequency(manualHold, channel.frequency),
      lastHeard,
      count: stat?.count ?? calls.length,
    };
  }), [channels, state.parallelChannels, state.status, state.currentFrequency, state.signalStrength, callLog, manualHold, stats]);
}

export interface SystemStats {
  cpuPercent: number;
  memPercent: number;
  tempCelsius?: number | null;
  transcription: { queued: number; workers: number };
}

const REFRESH_MS = 30_000;

/** The last 24h of stats and hourly activity, and a host snapshot; refreshed every 30s. */
export function useInsights() {
  const [stats, setStats] = useState<TransmissionStats | null>(null);
  const [activity, setActivity] = useState<ActivityBucket[]>([]);
  const [sys, setSys] = useState<SystemStats | null>(null);
  useEffect(() => {
    let alive = true;
    const load = async () => {
      const [s, a, y] = await Promise.all([
        apiJson<TransmissionStats>('/api/history/stats?days=1'),
        apiJson<ActivityBucket[]>('/api/history/activity?days=1'),
        apiJson<SystemStats>('/api/system/stats'),
      ]);
      if (!alive) return;
      if (s) setStats(s);
      if (a) setActivity(a.slice(-24));
      if (y) setSys(y);
    };
    load();
    const t = setInterval(load, REFRESH_MS);
    return () => { alive = false; clearInterval(t); };
  }, []);
  return { stats, activity, sys };
}

export type { SdrDeviceState };
