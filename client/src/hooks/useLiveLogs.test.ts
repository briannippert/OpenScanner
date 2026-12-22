import { act, renderHook } from '@testing-library/react';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { FakeSocket } from '../test/fakeSocket';
import { useLiveLogs } from './useLiveLogs';

beforeEach(() => { vi.useFakeTimers(); FakeSocket.all = []; vi.stubGlobal('WebSocket', FakeSocket); });
afterEach(() => { vi.useRealTimers(); vi.unstubAllGlobals(); });

it('passes on calls and summaries to the newest callbacks, and nothing else', () => {
  const stale = vi.fn();
  const onLog = vi.fn();
  const onSummary = vi.fn();
  const { rerender } = renderHook((p: { log: typeof onLog }) => useLiveLogs(p.log, onSummary), { initialProps: { log: stale } });
  rerender({ log: onLog });
  const ws = FakeSocket.last();
  act(() => {
    ws.message('NEW_LOG', { id: 'a' });
    ws.message('INCIDENT_SUMMARY', { incidentId: 'i' });
    ws.message('STATE_UPDATE', {});
    ws.message('NEW_LOG');
    ws.raw('not json');
    ws.raw(new ArrayBuffer(2));
  });
  expect(stale).not.toHaveBeenCalled();
  expect(onLog.mock.calls).toEqual([[{ id: 'a' }]]);
  expect(onSummary.mock.calls).toEqual([[{ incidentId: 'i' }]]);
  expect(FakeSocket.all).toHaveLength(1); // new callbacks don't reconnect
});

it('reconnects after a drop, but not after leaving the page', () => {
  const { result, unmount } = renderHook(() => useLiveLogs(() => {}));
  act(() => FakeSocket.last().open());
  expect(result.current).toBe(true);
  act(() => FakeSocket.last().drop());
  expect(result.current).toBe(false);
  act(() => { vi.advanceTimersByTime(3000); });
  expect(FakeSocket.all).toHaveLength(2);
  act(() => FakeSocket.last().drop());
  unmount();
  vi.advanceTimersByTime(10_000);
  expect(FakeSocket.all).toHaveLength(2);
  expect(FakeSocket.last().closed).toBe(true);
});
