import { renderHook, act } from '@testing-library/react';
import { describe, it, expect, vi, afterEach } from 'vitest';
import { useWakeLock } from './useWakeLock';

/** A wake lock API whose requests resolve only when the test says so. */
function fakeWakeLock() {
  const pending: Array<(lock: WakeLockSentinel) => void> = [];
  const released: number[] = [];
  let next = 0;
  const request = vi.fn(() => new Promise<WakeLockSentinel>(resolve => pending.push(resolve)));
  Object.defineProperty(navigator, 'wakeLock', { value: { request }, configurable: true });
  const grant = async () => {
    const id = next++;
    const lock = {
      release: vi.fn(async () => { released.push(id); }),
      addEventListener: vi.fn(),
    } as unknown as WakeLockSentinel;
    await act(async () => { pending.shift()!(lock); });
    return id;
  };
  return { request, grant, released };
}

describe('useWakeLock', () => {
  afterEach(() => { delete (navigator as { wakeLock?: unknown }).wakeLock; });

  it('releases a lock granted after the scanner went idle', async () => {
    const api = fakeWakeLock();
    const { rerender } = renderHook(({ active }) => useWakeLock(active), { initialProps: { active: true } });
    rerender({ active: false }); // idle before the request resolved

    const id = await api.grant();

    expect(api.released).toEqual([id]);
  });

  it('holds one lock across busy status changes and releases it when idle', async () => {
    const api = fakeWakeLock();
    const { rerender } = renderHook(({ active }) => useWakeLock(active), { initialProps: { active: true } });
    const id = await api.grant();
    rerender({ active: true });
    expect(api.request).toHaveBeenCalledTimes(1);

    rerender({ active: false });

    expect(api.released).toEqual([id]);
  });
});
