import { afterEach, describe, it, expect, vi } from 'vitest';
import { act, renderHook } from '@testing-library/react';
import { ago, channelColor, dbToPercent, last24Hours, modeLabel, useChannelActivity, useInsights } from './opsData';
import type { CallLog, Channel, ParallelChannelState, ScannerState } from '../../types';
import type { TransmissionStats } from '../../lib/stats';

const channel = (frequency: number, alphaTag: string): Channel => ({
  id: frequency, frequency, alphaTag, license: '', type: '', tone: '', description: '', mode: 'NFM', tag: '', avoid: false,
});

const call = (frequency: number, timestamp: string): CallLog => ({
  id: timestamp, frequency, timestamp, alphaTag: '', description: '',
});

describe('channelColor', () => {
  it('is stable for a name and drawn from the palette', () => {
    expect(channelColor('Fire Dispatch')).toBe(channelColor('Fire Dispatch'));
    expect(channelColor('Fire Dispatch')).toMatch(/^#[0-9a-f]{6}$/i);
  });

  it('can reach every color in the palette', () => {
    const colors = new Set('abcdefghijklmnopqrstuvwxyz'.split('').map(channelColor));
    expect(colors.size).toBe(10);
  });
});

describe('ago', () => {
  const now = Date.parse('2026-03-06T12:00:00Z');

  it.each([
    [undefined, '—'],
    ['2026-03-06T11:59:55Z', 'now'],
    ['2026-03-06T11:59:15Z', '45s'],
    ['2026-03-06T11:48:00Z', '12m'],
    ['2026-03-06T09:00:00Z', '3h'],
    ['2026-03-04T12:00:00Z', '2d'],
    ['2026-03-06T12:00:30Z', 'now'], // clock skew: a call "from the future" is not negative
  ])('%s → %s', (iso, expected) => {
    expect(ago(iso, now)).toBe(expected);
  });

  it('reads a timestamp without a zone as UTC, as the server sends them', () => {
    expect(ago('2026-03-06T11:48:00', now)).toBe('12m');
    expect(ago('2026-03-06T06:48:00-05:00', now)).toBe('12m');
  });
});

describe('modeLabel', () => {
  it.each([['NFM', 'FM'], ['nfm', 'FM'], ['p25', 'P25'], [undefined, '']])('%s → %s', (mode, expected) => {
    expect(modeLabel(mode)).toBe(expected);
  });
});

describe('dbToPercent', () => {
  it.each([[-80, 0], [-60, 0], [-35, 50], [-10, 100], [0, 100]])('%d dB → %d%%', (db, expected) => {
    expect(dbToPercent(db)).toBe(expected);
  });
});

describe('last24Hours', () => {
  const now = Date.parse('2026-03-06T12:34:00Z');

  it('returns 24 hourly buckets ending with the current hour, zero-filled', () => {
    const buckets = last24Hours([
      { hour: '2026-03-06T12:00:00Z', count: 5 },
      { hour: '2026-03-06T02:00:00', count: 2 }, // no zone: UTC
      { hour: '2026-03-04T12:00:00Z', count: 99 }, // outside the window
    ], now);

    expect(buckets).toHaveLength(24);
    expect(buckets[0].hour).toBe('2026-03-05T13:00:00.000Z');
    expect(buckets[23]).toEqual({ hour: '2026-03-06T12:00:00.000Z', count: 5 });
    expect(buckets.find(b => b.hour === '2026-03-06T02:00:00.000Z')?.count).toBe(2);
    expect(buckets.reduce((n, b) => n + b.count, 0)).toBe(7);
  });
});

describe('useChannelActivity', () => {
  const fire = channel(154.43, 'Fire');
  const pd = channel(155.25, 'PD');
  const idle: ScannerState = { status: 'SCANNING', signalStrength: 0 };

  const run = (state: ScannerState, log: CallLog[] = [], hold?: number, stats: TransmissionStats | null = null) =>
    renderHook(() => useChannelActivity([fire, pd], state, log, hold, stats)).result.current;

  it('counts and dates calls from the live log until stats load', () => {
    const [f, p] = run(idle, [call(154.43, '2026-03-06T10:00:00Z'), call(154.43, '2026-03-06T11:00:00Z')]);
    expect(f).toMatchObject({ count: 2, lastHeard: '2026-03-06T11:00:00Z', active: false, held: false });
    expect(p).toMatchObject({ count: 0, lastHeard: undefined });
  });

  it('prefers stats counts once loaded, and the later of the two last-heard times', () => {
    const stats = {
      channels: [{ alphaTag: 'Fire', frequency: 154.43, count: 40, lastHeard: '2026-03-06T09:00:00Z' }],
    } as unknown as TransmissionStats;
    const [f, p] = run(idle, [call(154.43, '2026-03-06T11:00:00Z')], undefined, stats);

    expect(f).toMatchObject({ count: 40, lastHeard: '2026-03-06T11:00:00Z' });
    expect(p.count).toBe(0); // left out of the stats: no calls in the window
  });

  it('uses the single-tuner frequency when there is no parallel scan', () => {
    const [f, p] = run({ status: 'RECEIVING', signalStrength: 70, currentFrequency: 155.25 }, [], 155.25);
    expect(f).toMatchObject({ active: false, signal: 0 });
    expect(p).toMatchObject({ active: true, signal: 70, held: true });

    // A held channel reports MONITORING, which is still reception.
    expect(run({ status: 'MONITORING', signalStrength: 30, currentFrequency: 155.25 })[1].active).toBe(true);
  });

  it('uses parallel channel state when present', () => {
    const parallel: ParallelChannelState[] = [
      { channel: fire, isActive: true, signalStrength: -35, isRecording: true },
      { channel: pd, isActive: false, signalStrength: -20, isRecording: false },
    ];
    const [f, p] = run({ status: 'RECEIVING', signalStrength: 99, currentFrequency: 155.25, parallelChannels: parallel });

    expect(f).toMatchObject({ active: true, signal: 50 });
    expect(f.live).toBe(parallel[0]);
    expect(p).toMatchObject({ active: false, signal: 0 });
  });
});

describe('useInsights', () => {
  afterEach(() => { vi.useRealTimers(); vi.unstubAllGlobals(); vi.restoreAllMocks(); });

  it('stops asking while the page is hidden and catches up when it is shown', async () => {
    vi.useFakeTimers();
    const get = vi.fn(async () => new Response('null', { headers: { 'content-type': 'application/json' } }));
    vi.stubGlobal('fetch', get);
    const wait = (ms: number) => act(async () => { await vi.advanceTimersByTimeAsync(ms); });
    const show = (state: 'hidden' | 'visible') => {
      vi.spyOn(document, 'visibilityState', 'get').mockReturnValue(state);
      document.dispatchEvent(new Event('visibilitychange'));
    };
    const { unmount } = renderHook(() => useInsights());
    await wait(30_000);
    expect(get).toHaveBeenCalledTimes(6); // three requests each time
    show('hidden');
    await wait(300_000);
    expect(get).toHaveBeenCalledTimes(6);
    show('visible');
    await wait(0);
    expect(get).toHaveBeenCalledTimes(9);
    show('visible');
    await wait(0);
    expect(get).toHaveBeenCalledTimes(9);
    unmount();
  });
});
