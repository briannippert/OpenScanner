import { act, renderHook, waitFor } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { notifyGroupsChanged, useScanGroups } from './useScanGroups';

const group = { id: 2, name: 'Fire', avoid: false };
const response = (value: unknown) => ({ ok: true, json: async () => value });

afterEach(() => vi.unstubAllGlobals());

describe('scan group requests', () => {
  it('shares one read per revision across the dashboard and manager', async () => {
    const updated = { ...group, avoid: true };
    const fetch = vi.fn().mockResolvedValueOnce(response([group]))
      .mockResolvedValueOnce(response({})).mockResolvedValueOnce(response([updated]));
    vi.stubGlobal('fetch', fetch);
    const dashboard = renderHook(() => useScanGroups());
    const manager = renderHook(() => useScanGroups());
    await waitFor(() => expect(manager.result.current.groups).toEqual([group]));
    await act(async () => { await dashboard.result.current.changeGroup('PUT', updated); });
    expect(manager.result.current.groups).toEqual([updated]);
    expect(dashboard.result.current.groups).toEqual([updated]);
    expect(fetch).toHaveBeenCalledTimes(3);
    expect(fetch).toHaveBeenNthCalledWith(2, '/api/scan-groups/2', expect.objectContaining({
      method: 'PUT', body: JSON.stringify({ name: 'Fire', avoid: true }),
    }));
  });

  it('ignores stale responses after an import and stops listening when closed', async () => {
    let resolveOld!: (data: ReturnType<typeof response>) => void;
    const old = new Promise(resolve => { resolveOld = resolve; });
    const fetch = vi.fn().mockReturnValueOnce(old).mockResolvedValue(response([group]));
    vi.stubGlobal('fetch', fetch);
    const { result, rerender } = renderHook((open) => useScanGroups(open), { initialProps: false });
    expect(fetch).not.toHaveBeenCalled();
    rerender(true);
    await act(async () => notifyGroupsChanged());
    await act(async () => resolveOld(response([])));
    expect(result.current.groups).toEqual([group]);
    rerender(false);
    notifyGroupsChanged();
    expect(fetch).toHaveBeenCalledTimes(2);
  });

  it('preserves groups after failed writes and recovers from invalid reads', async () => {
    const fetch = vi.fn().mockResolvedValueOnce(response({}))
      .mockResolvedValueOnce(response([group])).mockResolvedValueOnce({ ok: false });
    vi.stubGlobal('fetch', fetch);
    const { result } = renderHook(() => useScanGroups());
    await waitFor(() => expect(result.current.groupError).toMatch(/load/));
    await act(async () => notifyGroupsChanged());
    expect(result.current.groupError).toBe('');
    await act(async () => { expect(await result.current.changeGroup('DELETE', group)).toBe(false); });
    expect(result.current.groupError).toMatch(/save/);
    expect(result.current.groups).toEqual([group]);
    expect(fetch).toHaveBeenCalledTimes(3);
  });
});
