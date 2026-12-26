import { act, renderHook } from '@testing-library/react';
import { afterEach, describe, expect, it } from 'vitest';
import { useAppView } from './useAppView';

describe('useAppView', () => {
  afterEach(() => window.history.replaceState(null, '', '/'));

  it('opens map and report in the current tab and returns to Live Ops', () => {
    window.history.replaceState(null, '', '/');
    const { result } = renderHook(useAppView);

    act(() => result.current.openMap());
    expect(result.current.view).toBe('map');
    expect(window.location.pathname).toBe('/map');

    act(() => result.current.openReport());
    expect(result.current.view).toBe('report');
    expect(window.location.pathname).toBe('/report');

    act(() => result.current.openIncidents());
    expect(result.current.view).toBe('incidents');
    expect(window.location.pathname).toBe('/incidents');

    act(() => result.current.openLiveOps());
    expect(result.current.view).toBe('live');
    expect(window.location.pathname).toBe('/');
  });

  it('loads direct report URLs and follows browser navigation', () => {
    window.history.replaceState(null, '', '/report?date=2026-12-03');
    const { result } = renderHook(useAppView);
    expect(result.current.view).toBe('report');

    act(() => {
      window.history.replaceState(null, '', '/map');
      window.dispatchEvent(new PopStateEvent('popstate'));
    });
    expect(result.current.view).toBe('map');
  });
});
