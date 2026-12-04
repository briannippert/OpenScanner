import { renderHook, act } from '@testing-library/react';
import { describe, it, expect, beforeEach } from 'vitest';
import { useDashboardLayout } from './useDashboardLayout';

describe('useDashboardLayout', () => {
  beforeEach(() => localStorage.clear());

  it('defaults to the Ops layout', () => {
    const { result } = renderHook(() => useDashboardLayout());
    expect(result.current[0]).toBe('ops');
  });

  it('remembers a switch to Classic and tells every user of the hook', () => {
    const a = renderHook(() => useDashboardLayout());
    const b = renderHook(() => useDashboardLayout());
    act(() => a.result.current[1]('classic'));
    expect(localStorage.getItem('dashboardLayout')).toBe('classic');
    expect(a.result.current[0]).toBe('classic');
    expect(b.result.current[0]).toBe('classic');
    expect(renderHook(() => useDashboardLayout()).result.current[0]).toBe('classic');
  });

  it('follows a change made in another tab', () => {
    const { result } = renderHook(() => useDashboardLayout());
    act(() => {
      localStorage.setItem('dashboardLayout', 'classic');
      window.dispatchEvent(new StorageEvent('storage', { key: 'dashboardLayout' }));
    });
    expect(result.current[0]).toBe('classic');
  });
});
