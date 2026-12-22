import { act, renderHook } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { CallLog, Channel, FireToneSet, RadioAlias, RadioEvent } from '../types';
import { FakeSocket } from '../test/fakeSocket';
import { groupsChanged } from './useScanGroups';
import { useScannerSocket } from './useScannerSocket';

const log = (id: string, extra: Partial<CallLog> = {}) => ({ id, timestamp: '2026-12-21T10:00:00Z', frequency: 155, alphaTag: 'PD', ...extra }) as CallLog;
const channel = (extra: Partial<Channel> = {}) => ({ id: 1, frequency: 155, alphaTag: 'PD', ...extra }) as Channel;

type Reply = { status?: number; body?: unknown; text?: string; headers?: Record<string, string> } | 'offline';
let replies: Record<string, Reply>;
/** Requests that change something, as "METHOD url body". */
let writes: string[];
let gets: string[];

beforeEach(() => {
  vi.useFakeTimers();
  vi.spyOn(console, 'error').mockImplementation(() => {});
  vi.spyOn(console, 'warn').mockImplementation(() => {});
  FakeSocket.all = [];
  writes = [];
  gets = [];
  replies = {
    'GET /api/scanner/mutes': { body: { groups: ['Fire'], scanGroups: [{ id: 7, muted: true }] } },
    'GET /api/history': { body: [log('old')] },
  };
  vi.stubGlobal('WebSocket', FakeSocket);
  vi.stubGlobal('fetch', vi.fn(async (url: string, init?: RequestInit) => {
    const method = init?.method ?? 'GET';
    if (method === 'GET') gets.push(url);
    else writes.push(`${method} ${url}${init?.body ? ` ${String(init.body)}` : ''}`);
    const reply = replies[`${method} ${url}`] ?? { body: [] };
    if (reply === 'offline') throw new TypeError('Failed to fetch');
    return new Response(reply.text ?? JSON.stringify(reply.body ?? {}), {
      status: reply.status ?? 200,
      headers: { 'content-type': reply.text ? 'text/plain' : 'application/json', ...reply.headers },
    });
  }));
});
afterEach(() => { vi.useRealTimers(); vi.unstubAllGlobals(); vi.restoreAllMocks(); });

const settle = (ms = 0) => act(async () => { await vi.advanceTimersByTimeAsync(ms); });
async function start() {
  const hook = renderHook(() => useScannerSocket());
  await settle();
  act(() => FakeSocket.last().open());
  await settle();
  return { hook, s: () => hook.result.current, ws: FakeSocket.last };
}

describe('the connection', () => {
  it('reports connecting, connected and lost, then reconnects after three seconds', async () => {
    const hook = renderHook(() => useScannerSocket());
    expect(hook.result.current).toMatchObject({ isConnected: false, hasConnected: false });
    act(() => FakeSocket.last().open());
    expect(hook.result.current).toMatchObject({ isConnected: true, hasConnected: true, reconnectAt: null });

    act(() => FakeSocket.last().drop());
    expect(hook.result.current).toMatchObject({ isConnected: false, hasConnected: true, reconnectAt: Date.now() + 3000 });
    await settle(2900);
    expect(FakeSocket.all).toHaveLength(1);
    await settle(200);
    expect(FakeSocket.all).toHaveLength(2);
    act(() => FakeSocket.last().open());
    expect(hook.result.current).toMatchObject({ isConnected: true, reconnectAt: null });
  });

  it('closes and stays closed once the page is gone', async () => {
    const { hook, ws } = await start();
    hook.unmount();
    expect(ws().closed).toBe(true);
    ws().drop();
    await vi.advanceTimersByTimeAsync(10_000);
    expect(FakeSocket.all).toHaveLength(1);
  });

  it('survives messages it does not understand', async () => {
    const { s, ws } = await start();
    act(() => { ws().raw('not json'); ws().message('SOMETHING_NEW', 1); ws().message('STATE_UPDATE', { status: 'RECEIVING', signalStrength: 5 }); });
    expect(s().scannerState.status).toBe('RECEIVING');
  });
});

describe('live messages', () => {
  it('ignores a state update that repeats the last one', async () => {
    const { s, ws } = await start();
    act(() => ws().message('STATE_UPDATE', { status: 'SCANNING', signalStrength: 1 }));
    const first = s().scannerState;
    act(() => ws().message('STATE_UPDATE', { status: 'SCANNING', signalStrength: 1 }));
    expect(s().scannerState).toBe(first);
  });

  it('keeps what did not change, so a new signal level does not redraw the whole page', async () => {
    const { s, ws } = await start();
    const update = (signalStrength: number, status = 'SCANNING') =>
      act(() => ws().message('STATE_UPDATE', { status: 'SCANNING', signalStrength, devices: [{ id: 'sn:1', status }] }));
    update(1);
    const { scannerState, channels, changeMute } = s();
    update(2);
    expect(s().scannerState.signalStrength).toBe(2);
    expect(s().scannerState.devices).toBe(scannerState.devices);
    expect(s().channels).toBe(channels);
    expect(s().changeMute).toBe(changeMute);
    update(3, 'IDLE');
    expect(s().scannerState.devices![0].status).toBe('IDLE');
  });

  it('fills in scanned channels from its own list, and fetches the list again once for one it lacks', async () => {
    replies['GET /api/channels'] = { body: [channel()] };
    const { s, ws } = await start();
    const update = (signalStrength: number, ...ids: number[]) => act(() => ws().message('STATE_UPDATE', {
      status: 'SCANNING', signalStrength, parallelChannels: ids.map(channelId => ({ channelId, isActive: true, signalStrength: -20, isRecording: false })),
    }));
    const names = () => s().scannerState.parallelChannels!.map(p => p.channel.alphaTag);
    const fetches = () => gets.filter(u => u === '/api/channels').length;
    expect(ws().url).toContain('?state=compact');
    update(1, 1);
    expect(names()).toEqual(['PD']);

    replies['GET /api/channels'] = { body: [channel(), channel({ id: 2, frequency: 156, alphaTag: 'Fire' })] };
    const before = fetches();
    update(2, 1, 2, 3);
    await settle();
    expect(names()).toEqual(['PD', 'Fire']);
    update(3, 1, 2, 3);
    await settle();
    const after = fetches();
    update(4, 1, 2, 3);
    await settle();
    expect(after).toBeGreaterThan(before);
    expect(fetches()).toBe(after);
  });

  it('holds the newest state while the page is hidden, but still takes calls', async () => {
    const { s, ws } = await start();
    const show = (state: 'hidden' | 'visible') => act(() => {
      vi.spyOn(document, 'visibilityState', 'get').mockReturnValue(state);
      document.dispatchEvent(new Event('visibilitychange'));
    });
    act(() => ws().message('STATE_UPDATE', { status: 'SCANNING', signalStrength: 1 }));
    show('hidden');
    act(() => {
      ws().message('STATE_UPDATE', { status: 'RECEIVING', signalStrength: 2 });
      ws().message('STATE_UPDATE', { status: 'MONITORING', signalStrength: 3 });
      ws().message('NEW_LOG', log('while hidden'));
    });
    expect(s().scannerState.signalStrength).toBe(1);
    expect(s().callLog[0].id).toBe('while hidden');
    show('visible');
    expect(s().scannerState).toMatchObject({ status: 'MONITORING', signalStrength: 3 });
    act(() => ws().message('STATE_UPDATE', { status: 'SCANNING', signalStrength: 4 }));
    show('visible');
    expect(s().scannerState.signalStrength).toBe(4);
  });

  it('puts a new call first and updates one already listed in place', async () => {
    const { s, ws } = await start();
    act(() => ws().message('NEW_LOG', log('new')));
    act(() => ws().message('NEW_LOG', log('old', { transcription: 'Engine 4' })));
    expect(s().callLog.map(l => [l.id, l.transcription])).toEqual([['new', undefined], ['old', 'Engine 4']]);
  });

  it('keeps as many calls as the server says', async () => {
    replies['GET /api/history'] = { body: [log('a'), log('b')], headers: { 'X-Call-List-Length': '2' } };
    const { s, ws } = await start();
    act(() => ws().message('NEW_LOG', log('c')));
    expect(s().callLog.map(l => l.id)).toEqual(['c', 'a']);
  });

  it('adds each tone-out once', async () => {
    const { s, ws } = await start();
    const event = { id: 'e1', type: 'TONE_OUT' } as unknown as RadioEvent;
    act(() => { ws().message('NEW_EVENT', event); ws().message('NEW_EVENT', event); });
    expect(s().radioEvents).toHaveLength(1);
  });

  it('keeps the newest summary of an incident', async () => {
    const { s, ws } = await start();
    act(() => { ws().message('INCIDENT_SUMMARY', { incidentId: 'i', headline: 'Smoke' }); ws().message('INCIDENT_SUMMARY', { incidentId: 'i', headline: 'Fire' }); });
    expect([...s().incidentSummaries.values()]).toEqual([{ incidentId: 'i', headline: 'Fire' }]);
  });

  it('follows a software update and shows server errors', async () => {
    const { s, ws } = await start();
    act(() => { ws().message('UPDATE_PROGRESS', { state: 'updating', line: 'Downloading' }); ws().message('UPDATE_PROGRESS', { line: 'Installing' }); ws().message('ERROR', 'Radio unplugged'); });
    expect(s()).toMatchObject({ updateState: 'updating', updateLog: ['Downloading', 'Installing'], errorMsg: 'Radio unplugged' });
    act(() => s().seedUpdate([], 'idle'));
    expect(s()).toMatchObject({ updateState: 'idle', updateLog: [] });
  });

  it('reloads channels and mutes once for a burst of mute changes, and when groups change', async () => {
    const { s, ws } = await start();
    expect(s()).toMatchObject({ mutedGroups: ['Fire'], scanMutes: [{ id: 7, muted: true }] });
    const count = () => gets.filter(u => u === '/api/channels').length;
    const before = count();
    act(() => { ws().message('MUTES_CHANGED'); ws().message('MUTES_CHANGED'); });
    await settle(60);
    expect(count()).toBe(before + 1);
    act(() => { window.dispatchEvent(new Event(groupsChanged)); });
    await settle();
    expect(count()).toBe(before + 2);
  });
});

describe('loading', () => {
  it('stops showing "loading" even when the server cannot be reached', async () => {
    for (const path of ['channels', 'history', 'events', 'aliases', 'firetones', 'scanner/mutes']) replies[`GET /api/${path}`] = 'offline';
    const { s } = await start();
    expect(s()).toMatchObject({ channelsLoaded: true, logLoaded: true, channels: [], callLog: [] });
  });
});

describe('commands', () => {
  it.each([
    ['scan', [], 'DELETE /api/scanner/hold'],
    ['hold', [155], 'PUT /api/scanner/hold {"frequency":155}'],
    ['start', [], 'PUT /api/scanner/power {"enabled":true}'],
    ['stop', [], 'PUT /api/scanner/power {"enabled":false}'],
    ['set_squelch', [undefined, -60], 'PUT /api/scanner/squelch {"value":-60}'],
    ['set_gain', [undefined, 30], 'PUT /api/scanner/gain {"value":30}'],
    ['set_ppm', [undefined, 2], 'PUT /api/scanner/ppm {"value":2}'],
    ['debug_spectrum', [155, 40, 'b'], 'POST /api/scanner/debug-spectrum {"frequency":155,"gain":40,"deviceId":"b"}'],
  ] as [string, [number?, number?, string?], string][])('%s', async (action, args, expected) => {
    const { s } = await start();
    await act(async () => { await s().sendCommand(action, ...args); });
    expect(writes).toEqual([expected]);
  });

  it('skips the tuned channel for a while, or resumes scanning when none is tuned', async () => {
    const { s } = await start();
    act(() => { s().handleSkip(155); s().handleSkip(); });
    expect(writes).toEqual(['POST /api/scanner/avoids {"frequency":155,"duration":10}', 'DELETE /api/scanner/hold']);
  });

  it('mutes a channel, a group and a scan group, and clears all mutes', async () => {
    const { s } = await start();
    for (const target of [channel({ muted: false }), 'Fire', 'EMS', 7, undefined]) await act(async () => { await s().changeMute(target); });
    expect(writes).toEqual([
      'PUT /api/channels/1/mute {"muted":true}',
      'PUT /api/scanner/mutes/group {"tag":"Fire","muted":false}', // already muted
      'PUT /api/scanner/mutes/group {"tag":"EMS","muted":true}',
      'PUT /api/scan-groups/7/mute {"muted":false}',
      'DELETE /api/scanner/mutes',
    ]);
  });
});

describe('saving', () => {
  it('creates what is new, updates what exists, and reloads the list', async () => {
    const { s } = await start();
    const before = gets.length;
    await act(async () => {
      expect(await s().handleSaveChannel(channel({ id: undefined }))).toBe(true);
      await s().handleSaveChannel(channel());
      await s().handleDeleteChannel(1);
      expect(await s().handleSaveFireTone({ id: 3 } as FireToneSet)).toBe(true);
      await s().handleSaveFireTone({} as FireToneSet);
      await s().handleDeleteFireTone(3);
      await s().handleSaveAlias({ id: 4 } as RadioAlias);
      await s().handleSaveAlias({} as RadioAlias);
      await s().handleDeleteAlias(4);
    });
    expect(writes.map(w => w.split(' ').slice(0, 2).join(' '))).toEqual([
      'POST /api/channels', 'PUT /api/channels/1', 'DELETE /api/channels/1',
      'PUT /api/firetones/3', 'POST /api/firetones', 'DELETE /api/firetones/3',
      'PUT /api/aliases/4', 'POST /api/aliases', 'DELETE /api/aliases/4',
    ]);
    const reloaded = gets.slice(before);
    for (const path of ['channels', 'firetones', 'aliases']) expect(reloaded.filter(u => u === `/api/${path}`), path).toHaveLength(3);
    expect(s().errorMsg).toBeNull();
  });

  it('says why a save failed', async () => {
    const { s } = await start();
    replies['PUT /api/channels/1'] = { status: 400, text: 'Frequency already used.' };
    await act(async () => { expect(await s().handleSaveChannel(channel())).toBe(false); });
    expect(s().errorMsg).toBe('Saving the channel failed: Frequency already used.');
    replies['PUT /api/channels/1'] = { status: 500 };
    await act(async () => { await s().handleSaveChannel(channel()); });
    expect(s().errorMsg).toBe('Saving the channel failed (the server returned 500).');
    replies['PUT /api/channels/1'] = 'offline';
    await act(async () => { await s().handleSaveChannel(channel()); });
    expect(s().errorMsg).toBe('Saving the channel failed: could not reach the server.');
  });

  it('removes a call or the tone-outs only once the server has', async () => {
    replies['GET /api/events'] = { body: [{ id: 'e1' }] };
    const { s } = await start();
    replies['DELETE /api/history/old'] = replies['DELETE /api/events'] = { status: 500 };
    await act(async () => { await s().deleteEntry('old'); await s().clearEvents(); });
    expect([s().callLog.length, s().radioEvents.length]).toEqual([1, 1]);
    delete replies['DELETE /api/history/old'];
    delete replies['DELETE /api/events'];
    await act(async () => { await s().deleteEntry('old'); await s().clearEvents(); });
    expect([s().callLog.length, s().radioEvents.length]).toEqual([0, 0]);
  });
});

describe('aliases', () => {
  it('names a radio only on the channel its alias belongs to', async () => {
    replies['GET /api/aliases'] = { body: [{ kind: 'SRC', value: 214, alphaTag: 'PD', frequency: 155.0325, name: 'Unit 214' }] };
    const { s } = await start();
    expect(s().nameFor('SRC', 214, 'PD', 155.03250001)).toBe('Unit 214');
    expect(s().nameFor('SRC', 214, 'Fire', 155.0325)).toBeUndefined();
    expect(s().nameFor('TG', 214, 'PD', 155.0325)).toBeUndefined();
    expect(s().nameFor('SRC', undefined as never, 'PD', 155.0325)).toBeUndefined();
  });

  it('counts imported aliases and loads candidates', async () => {
    replies['POST /api/aliases/import'] = { body: { added: 3 } };
    replies['GET /api/aliases/candidates?days=7'] = { body: [{ value: 9 }] };
    const { s } = await start();
    await act(async () => { expect(await s().importAliases([])).toBe(3); s().refreshAliasCandidates(); });
    expect(s().aliasCandidates).toEqual([{ value: 9 }]);
    replies['POST /api/aliases/import'] = { status: 500 };
    await act(async () => { expect(await s().importAliases([])).toBe(0); });
  });
});
