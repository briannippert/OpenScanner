import { act, renderHook } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { Channel, RadioEvent } from '../types';
import { FakeSocket } from '../test/fakeSocket';
import { useScannerApp } from './useScannerApp';

vi.mock('../lazyDialogs', () => ({ preloadDialogs: vi.fn() }));

let writes: string[];
let update: { updateAvailable: boolean };
let ai: { supported: boolean; enabled: boolean };
beforeEach(() => {
  vi.useFakeTimers();
  localStorage.clear();
  writes = [];
  update = { updateAvailable: false };
  ai = { supported: false, enabled: false };
  FakeSocket.all = [];
  vi.stubGlobal('WebSocket', FakeSocket);
  vi.stubGlobal('fetch', vi.fn(async (url: string, init?: RequestInit) => {
    if (init?.method && init.method !== 'GET') writes.push(`${init.method} ${url}${init.body ? ` ${String(init.body)}` : ''}`);
    const body = url.includes('/update/status') ? update : url.includes('/ai/capabilities') ? ai : url.includes('/mutes') || url.includes('/settings') ? {} : [];
    return new Response(JSON.stringify(body));
  }));
  vi.spyOn(console, 'error').mockImplementation(() => {});
});
afterEach(() => { vi.useRealTimers(); vi.unstubAllGlobals(); vi.restoreAllMocks(); });

const settle = (ms = 0) => act(async () => { await vi.advanceTimersByTimeAsync(ms); });
const control = () => FakeSocket.all.find(s => s.url.includes('/ws/control'))!;
const state = (payload: object) => act(() => control().message('STATE_UPDATE', { status: 'RECEIVING', signalStrength: 0, ...payload }));
const press = (key: string, init: KeyboardEventInit = {}) => act(() => { window.dispatchEvent(new KeyboardEvent('keydown', { key, ...init })); });
async function start() {
  const hook = renderHook(() => useScannerApp());
  await settle();
  act(() => control().open());
  await settle();
  writes.length = 0;
  return { hook, app: () => hook.result.current };
}
const pd = { id: 1, frequency: 155.0325, alphaTag: 'PD' } as Channel;

describe('hold and skip', () => {
  it('act on the active channel of a wideband scan, which has no tuned frequency', async () => {
    const { app } = await start();
    state({ currentFrequency: null, parallelChannels: [{ isActive: false, channel: { ...pd, frequency: 1 } }, { isActive: true, channel: pd }] });
    act(() => { app().holdCurrent(); app().skipCurrent(); });
    await settle();
    expect(writes).toEqual(['PUT /api/scanner/hold {"frequency":155.0325}', 'POST /api/scanner/avoids {"frequency":155.0325,"duration":10}']);
  });

  it('act on the tuned frequency otherwise, and H resumes what is held', async () => {
    const { app } = await start();
    state({ currentFrequency: 154.43 });
    press('h');
    state({ currentFrequency: 154.43, manualHoldFrequency: 154.43 });
    press('h');
    act(() => app().resumeScan());
    expect(writes).toEqual(['PUT /api/scanner/hold {"frequency":154.43}', 'DELETE /api/scanner/hold', 'DELETE /api/scanner/hold']);
  });

  it('hold lifts an avoid first, and avoiding the held channel resumes', async () => {
    const { app } = await start();
    await act(async () => { await app().handleHold({ ...pd, avoid: true }); });
    expect(writes[0]).toMatch(/^PUT \/api\/channels\/1 .*"avoid":false/);
    expect(writes[1]).toBe('PUT /api/scanner/hold {"frequency":155.0325}');
    state({ manualHoldFrequency: 155.0325 });
    writes.length = 0;
    await act(async () => { await app().handleToggleAvoid(pd); });
    expect(writes[0]).toMatch(/"avoid":true/);
    expect(writes[1]).toBe('DELETE /api/scanner/hold');
  });
});

describe('volume', () => {
  it('unmutes to the level from before, even after a reload', async () => {
    localStorage.setItem('scannerVolume', '0.3');
    const { hook, app } = await start();
    expect(app().volume).toBe(0.3);
    press('m');
    expect(app().volume).toBe(0);
    hook.unmount();
    FakeSocket.all = [];
    const again = await start();
    expect(again.app().volume).toBe(0);
    press('m');
    expect(again.app().volume).toBe(0.3);
  });
});

describe('dialogs', () => {
  it('Ctrl+K toggles search and ? lists the shortcuts', async () => {
    const { app } = await start();
    press('k', { ctrlKey: true });
    expect(app().dialogs.isOpen('palette')).toBe(true);
    press('k', { metaKey: true });
    expect(app().dialogs.isOpen('palette')).toBe(false);
    expect(app().dialogs.wasOpened('palette')).toBe(true);
    press('?');
    expect(app().dialogs.isOpen('shortcuts')).toBe(true);
  });

  it('opens Settings on a setting, and forgets it once Settings moves on', async () => {
    const { app } = await start();
    act(() => app().openSettingsAt('notifications', 'Topic'));
    expect(app()).toMatchObject({ settingsSection: 'notifications', settingsFocus: { setting: 'Topic' } });
    act(() => app().setSettingsSection('audio'));
    expect(app()).toMatchObject({ settingsSection: 'audio', settingsFocus: null });
    act(() => app().openUpdate());
    expect(app().settingsSection).toBe('update');
    act(() => app().openSystemDebug());
    expect(app().settingsSection).toBe('diagnostics');
    act(() => app().closeSettings());
    expect(app().dialogs.isOpen('settings')).toBe(false);
  });

  it('offers the map once AI analysis was switched on in Settings', async () => {
    const { app } = await start();
    expect(app().mapAvailable).toBe(false);
    act(() => app().dialog.settings.open());
    ai = { supported: true, enabled: true };
    act(() => app().closeSettings());
    await settle();
    expect(app().mapAvailable).toBe(true);
  });

  it('RF debug tunes when opened and gives the radio back when closed', async () => {
    const { app } = await start();
    act(() => { app().setDebugFreq('154.4'); app().setDebugGain(20); });
    act(() => app().openDebug!());
    state({ status: 'DEBUG' });
    act(() => app().closeDebug());
    expect(writes).toEqual(['POST /api/scanner/debug-spectrum {"frequency":154.4,"gain":20}', 'DELETE /api/scanner/hold']);
    expect(app().dialogs.isOpen('rfDebug')).toBe(false);
  });
});

it('shows an update from the poll, but not while it is installing', async () => {
  const { app } = await start();
  expect(app().updateAvailable).toBe(false);
  update = { updateAvailable: true };
  await settle(120_000);
  expect(app().updateAvailable).toBe(true);
  act(() => control().message('UPDATE_PROGRESS', { state: 'updating' }));
  expect(app().updateAvailable).toBe(false);
});

it('asks for a click to start audio only while something is being received', async () => {
  const { app } = await start();
  expect(app().showAudioPrompt).toBe(false);
  state({});
  expect(app().showAudioPrompt).toBe(true);
});

it('links tone-outs to their recordings and points to one again when asked twice', async () => {
  const { app } = await start();
  act(() => {
    control().message('NEW_EVENT', { id: 'e1', type: 'TONE_OUT', transmissionId: 'c1' });
    control().message('NEW_EVENT', { id: 'e2', type: 'EMERGENCY', transmissionId: 'c2' });
    control().message('NEW_LOG', { id: 'c1' });
  });
  expect([...app().toneOutIds]).toEqual(['c1']);
  expect(app().eventTranscriptions.get('c1')).toBeNull(); // recorded, not transcribed yet
  act(() => app().handleEventClick({ transmissionId: 'c1' } as RadioEvent));
  const seq = app().highlightLog!.seq;
  act(() => app().openTransmission('c1'));
  expect(app().highlightLog).toEqual({ id: 'c1', seq: seq + 1 });
  act(() => app().clearCallLog());
  expect(app().eventTranscriptions.size).toBe(0);
});

it('shows a server error until it is dismissed', async () => {
  const { app } = await start();
  act(() => control().message('ERROR', 'Radio unplugged'));
  expect(app().scanner.errorMsg).toBe('Radio unplugged');
  act(() => app().dismissError());
  expect(app().scanner.errorMsg).toBeNull();
});
