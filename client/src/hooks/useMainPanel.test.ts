import { renderHook, act } from '@testing-library/react';
import { beforeEach, describe, expect, it } from 'vitest';
import { useMainPanel } from './useMainPanel';

describe('useMainPanel', () => {
  beforeEach(() => localStorage.clear());

  it('starts on calls, and ignores a saved value it does not know', () => {
    expect(renderHook(() => useMainPanel()).result.current[0]).toBe('calls');
    localStorage.setItem('dashboardMainPanel', 'nonsense');
    expect(renderHook(() => useMainPanel()).result.current[0]).toBe('calls');
  });

  it('remembers the choice without touching the layout', () => {
    const { result } = renderHook(() => useMainPanel());
    act(() => result.current[1]('split'));
    expect(result.current[0]).toBe('split');
    expect(localStorage.getItem('dashboardMainPanel')).toBe('split');
    expect(localStorage.getItem('dashboardLayout')).toBeNull();
  });
});
