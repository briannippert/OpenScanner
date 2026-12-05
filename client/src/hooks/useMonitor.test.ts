import { act, renderHook } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { canMonitor, MONITOR_SECONDS, useMonitor } from './useMonitor';
import type { Channel } from '../types';

const ch = (frequency: number, mode = 'NFM') => ({ frequency, mode, alphaTag: 'T' }) as Channel;

function respond(status: number, body: unknown = {}) {
  return Promise.resolve(new Response(JSON.stringify(body), { status }));
}

describe('canMonitor', () => {
  it('is true only for analog modes', () => {
    expect(canMonitor('NFM')).toBe(true);
    expect(canMonitor('fm')).toBe(true);
    expect(canMonitor('AM')).toBe(true);
    expect(canMonitor('P25')).toBe(false);
    expect(canMonitor('DMR')).toBe(false);
    expect(canMonitor(undefined)).toBe(false);
  });
});

describe('useMonitor', () => {
  let fetchMock: ReturnType<typeof vi.fn>;

  beforeEach(() => {
    vi.useFakeTimers();
    fetchMock = vi.fn(() => respond(200));
    vi.stubGlobal('fetch', fetchMock);
  });

  afterEach(() => {
    vi.useRealTimers();
    vi.unstubAllGlobals();
  });

  const bodyOf = (call: number) => JSON.parse(fetchMock.mock.calls[call][1].body as string);

  it('monitors for the default time, then clears by itself', async () => {
    const { result } = renderHook(() => useMonitor(vi.fn()));

    await act(() => result.current.toggleMonitor(ch(155.1)));
    expect(result.current.monitoring).toBe(155.1);
    expect(bodyOf(0)).toEqual({ frequency: 155.1, seconds: MONITOR_SECONDS });

    act(() => { vi.advanceTimersByTime(MONITOR_SECONDS * 1000); });
    expect(result.current.monitoring).toBeNull();
  });

  it('a second press on the same channel stops early', async () => {
    const { result } = renderHook(() => useMonitor(vi.fn()));

    await act(() => result.current.toggleMonitor(ch(155.1)));
    await act(() => result.current.toggleMonitor(ch(155.1)));

    expect(result.current.monitoring).toBeNull();
    expect(bodyOf(1)).toEqual({ frequency: 155.1, seconds: 0 });
  });

  it('switching channels ends the previous one', async () => {
    const { result } = renderHook(() => useMonitor(vi.fn()));

    await act(() => result.current.toggleMonitor(ch(155.1)));
    await act(() => result.current.toggleMonitor(ch(460.5)));

    expect(result.current.monitoring).toBe(460.5);
    const bodies = fetchMock.mock.calls.map((_, i) => bodyOf(i));
    expect(bodies).toContainEqual({ frequency: 155.1, seconds: 0 });
    expect(bodies).toContainEqual({ frequency: 460.5, seconds: MONITOR_SECONDS });
  });

  it('reports the server explanation when the channel is not being received', async () => {
    fetchMock.mockImplementation(() => respond(409, { error: 'Hold it first, then monitor.' }));
    const onError = vi.fn();
    const { result } = renderHook(() => useMonitor(onError));

    await act(() => result.current.toggleMonitor(ch(155.1)));

    expect(result.current.monitoring).toBeNull();
    expect(onError).toHaveBeenCalledWith('Hold it first, then monitor.');
  });
});
