import { act, renderHook } from '@testing-library/react';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { useTenCodes } from './useTenCodes';

let codes: unknown[];
let state: string;
let fail: number | 'offline' | null;
const calls: string[] = [];
const onError = vi.fn();
const settle = () => act(async () => { await new Promise(r => setTimeout(r)); });

beforeEach(() => {
  codes = [{ state: 'OH', code: '10-50', meaning: 'Crash', hidden: false }];
  state = 'OH';
  fail = null;
  calls.length = 0;
  onError.mockClear();
  vi.stubGlobal('fetch', vi.fn(async (url: string, init?: RequestInit) => {
    if (init?.method) {
      calls.push(`${init.method} ${url.replace(/^https?:\/\/[^/]+/, '')} ${String(init.body ?? '')}`.trim());
      if (fail === 'offline') throw new TypeError('Failed to fetch');
      return new Response('', { status: fail ?? 200 });
    }
    return new Response(JSON.stringify(url.includes('/api/tencodes') ? codes : { TenCodeState: state }));
  }));
});
afterEach(() => { vi.unstubAllGlobals(); });

it('reads the default state again when Settings closes', async () => {
  const { result, rerender } = renderHook((p: { open: boolean }) => useTenCodes([], p.open, onError), { initialProps: { open: false } });
  await settle();
  expect(result.current.defaultState).toBe('OH');
  state = 'PA';
  rerender({ open: true });
  await settle();
  expect(result.current.defaultState).toBe('OH');
  rerender({ open: false });
  await settle();
  expect(result.current.defaultState).toBe('PA');
});

it('saves and resets a code, then loads the list again', async () => {
  const { result } = renderHook(() => useTenCodes([], false, onError));
  await settle();
  const before = result.current.overrides;
  codes = [];
  await act(async () => { expect(await result.current.save({ state: 'OH', code: '10-50', meaning: 'Wreck', hidden: false })).toBe(true); });
  expect(result.current.overrides).not.toBe(before);
  await act(async () => { expect(await result.current.reset('OH', '10-50')).toBe(true); });
  expect(calls).toEqual(['PUT /api/tencodes/OH/10-50 {"meaning":"Wreck","hidden":false}', 'DELETE /api/tencodes/OH/10-50']);
  expect(onError).not.toHaveBeenCalled();
});

it('says so when a change is not saved', async () => {
  const { result } = renderHook(() => useTenCodes([], false, onError));
  await settle();
  fail = 500;
  await act(async () => { expect(await result.current.reset('OH', '10-50')).toBe(false); });
  expect(onError).toHaveBeenLastCalledWith('Resetting the 10-code failed (the server returned 500).');
  fail = 'offline';
  await act(async () => { expect(await result.current.reset('OH', '10-50')).toBe(false); });
  expect(onError).toHaveBeenLastCalledWith('Resetting the 10-code failed: could not reach the server.');
});
