import { act, renderHook, waitFor } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { useReceiver } from './useReceiver';

const radio = (zone: number) => ({ name: 'DM-1701', isSdr: false, zones: ['HOME', 'WORK'], zone });
const json = (body: unknown, status = 200) => Promise.resolve(new Response(JSON.stringify(body), { status }));

describe('useReceiver', () => {
  afterEach(() => vi.unstubAllGlobals());

  it('takes a server without the endpoint to be an SDR', async () => {
    const fetchMock = vi.fn(() => json({}, 404));
    vi.stubGlobal('fetch', fetchMock);
    const changed = vi.fn();
    const { result } = renderHook(() => useReceiver(true, changed, vi.fn()));
    await waitFor(() => expect(fetchMock).toHaveBeenCalled());
    expect(result.current.receiver.isSdr).toBe(true);
    expect(changed).not.toHaveBeenCalled();
  });

  it('changes the zone and reloads the channels', async () => {
    let zone = 0;
    vi.stubGlobal('fetch', vi.fn((_url: string, init?: RequestInit) => {
      if (init?.method === 'PUT') zone = JSON.parse(String(init.body)).zone;
      return json(radio(zone));
    }));
    const changed = vi.fn();
    const onError = vi.fn();
    const { result } = renderHook(() => useReceiver(true, changed, onError));
    await waitFor(() => expect(result.current.receiver.zone).toBe(0));
    changed.mockClear();
    await act(() => result.current.setZone(1));
    expect(result.current.receiver.zone).toBe(1);
    expect(changed).toHaveBeenCalledTimes(1);
    expect(onError).not.toHaveBeenCalled();
  });

  it('reports a refused zone change', async () => {
    vi.stubGlobal('fetch', vi.fn((_url: string, init?: RequestInit) =>
      init?.method === 'PUT' ? json({}, 404) : json(radio(0))));
    const changed = vi.fn();    // one function for every render, as the app passes
    const onError = vi.fn();
    const { result } = renderHook(() => useReceiver(true, changed, onError));
    await waitFor(() => expect(result.current.receiver.zone).toBe(0));
    await act(() => result.current.setZone(1));
    expect(onError).toHaveBeenCalledOnce();
    expect(result.current.receiver.zone).toBe(0);
  });

  it('ignores a zone read that started before a zone change', async () => {
    // The first read answers at once (a radio, zone 0); later reads are held.
    const reads: Array<(r: Response) => void> = [];
    let gets = 0;
    const fetchMock = vi.fn((_url: string, init?: RequestInit) => init?.method === 'PUT'
      ? json(radio(1))
      : gets++ === 0 ? json(radio(0)) : new Promise<Response>(resolve => { reads.push(resolve); }));
    vi.stubGlobal('fetch', fetchMock);
    const changed = vi.fn(), error = vi.fn(); // stable, as the app's callbacks are
    const { result } = renderHook(() => useReceiver(true, changed, error));
    await waitFor(() => expect(reads.length).toBe(1)); // the radio's poll is under way

    await act(() => result.current.setZone(1));
    // The read from before the change comes back late, with the old zone.
    await act(async () => { reads[0](new Response(JSON.stringify(radio(0)))); });

    expect(result.current.receiver.zone).toBe(1);
  });
});
