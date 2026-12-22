import { act, renderHook } from '@testing-library/react';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { latestPositions, unitName, useRadioData, type Protocol, type Report } from './useRadioData';

const report = (extra: Partial<Report> = {}): Report => ({
  protocol: 'P25', colorCode: null, slot: null, id: 1, received: '', frequency: 155, alphaTag: 'PD', nac: '293',
  kind: 'GPS', detail: '', unitId: 9, direction: 'SRC', lat: 41, lon: -81, ...extra,
});

it('names a unit by alias, number or neither', () => {
  expect(unitName(report(), () => 'Car 9')).toBe('Car 9 (9)');
  expect(unitName(report())).toBe('9');
  expect(unitName(report({ unitId: null }))).toBe('Unidentified');
});

it('keeps the newest position of each unit, separately for each system', () => {
  const rows = [
    report({ id: 5 }), report({ id: 4, lat: 40 }), report({ id: 3, nac: '100' }),
    report({ id: 2, lat: null }), report({ id: 1, kind: 'TEXT' }),
    report({ id: 6, unitId: null }), report({ id: 7, unitId: null, lat: 42 }),
  ];
  expect(latestPositions(rows).map(r => r.id)).toEqual([5, 3, 6, 7]);
});

const fetchMock = vi.fn();
const reply = (body: unknown, ok = true) => fetchMock.mockImplementation(async () => new Response(JSON.stringify(body), { status: ok ? 200 : 500 }));
const settle = (ms = 0) => act(async () => { await vi.advanceTimersByTimeAsync(ms); });
beforeEach(() => { vi.useFakeTimers(); fetchMock.mockReset(); vi.stubGlobal('fetch', fetchMock); vi.spyOn(console, 'error').mockImplementation(() => {}); });
afterEach(() => { vi.useRealTimers(); vi.unstubAllGlobals(); vi.restoreAllMocks(); });

it('polls, keeps the same rows while nothing changed, and notices a row filled in later', async () => {
  reply([report({ lat: null })]);
  const { result, unmount } = renderHook(() => useRadioData('P25', true, true));
  await settle();
  expect(String(fetchMock.mock.calls[0][0])).toContain('/api/p25-data?gpsOnly=true');
  const first = result.current.rows;
  await settle(5000);
  expect(fetchMock).toHaveBeenCalledTimes(2);
  expect(result.current.rows).toBe(first);
  reply([report()]);
  await settle(5000);
  expect(result.current.rows[0].lat).toBe(41);
  unmount();
  await vi.advanceTimersByTimeAsync(20_000);
  expect(fetchMock).toHaveBeenCalledTimes(3);
});

it('reports a failure, keeps the rows, and recovers', async () => {
  reply([report()]);
  const { result } = renderHook(() => useRadioData('P25'));
  await settle();
  reply({}, false);
  await settle(5000);
  expect(result.current).toMatchObject({ error: true, rows: [{ id: 1 }] });
  reply([report()]);
  await settle(5000);
  expect(result.current.error).toBe(false);
});

it("never shows one protocol's rows under another, and waits until enabled", async () => {
  reply([report()]);
  const { result, rerender } = renderHook((p: { protocol: Protocol; on: boolean }) => useRadioData(p.protocol, p.on), { initialProps: { protocol: 'P25', on: false } });
  await settle();
  expect(fetchMock).not.toHaveBeenCalled();
  rerender({ protocol: 'P25', on: true });
  await settle();
  expect(result.current.rows).toHaveLength(1);
  rerender({ protocol: 'DMR', on: true });
  expect(result.current.rows).toEqual([]);
});
