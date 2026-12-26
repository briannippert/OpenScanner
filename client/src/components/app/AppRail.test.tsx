import { beforeEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, within } from '@testing-library/react';
import AppRail from './AppRail';

const props = {
  view: 'live' as const,
  onOpenLiveOps: vi.fn(),
  isFullscreen: false,
  onToggleFullscreen: vi.fn(),
  onOpenFireTones: vi.fn(),
  onOpenSettings: vi.fn(),
  onOpenStats: vi.fn(),
  onOpenAliases: vi.fn(),
};

describe('AppRail', () => {
  beforeEach(() => { localStorage.clear(); vi.clearAllMocks(); });

  it('expands to show labels, keeps actions working, and remembers the choice', () => {
    const { unmount } = render(<AppRail {...props} />);
    const navigation = screen.getByRole('navigation', { name: 'Primary navigation' });
    expect(within(navigation).queryByText('Statistics')).not.toBeInTheDocument();

    fireEvent.click(within(navigation).getByRole('button', { name: 'Expand menu' }));
    expect(within(navigation).getByText('Statistics')).toBeInTheDocument();
    expect(localStorage.getItem('appMenuExpanded')).toBe('true');
    fireEvent.click(within(navigation).getByRole('button', { name: 'Statistics' }));
    expect(props.onOpenStats).toHaveBeenCalledOnce();

    unmount();
    render(<AppRail {...props} />);
    expect(screen.getByRole('button', { name: 'Collapse menu' })).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Collapse menu' }));
    expect(screen.queryByText('Statistics')).not.toBeInTheDocument();
    expect(localStorage.getItem('appMenuExpanded')).toBe('false');
  });

  it('marks the selected pane and lets the user return to Live Ops', () => {
    const onOpenMap = vi.fn();
    const { rerender } = render(<AppRail {...props} onOpenMap={onOpenMap} view="map" />);
    expect(screen.getByRole('button', { name: 'Call Map' })).toHaveAttribute('aria-current', 'page');

    fireEvent.click(screen.getByRole('button', { name: 'Live Ops' }));
    expect(props.onOpenLiveOps).toHaveBeenCalledOnce();

    rerender(<AppRail {...props} onOpenMap={onOpenMap} view="live" />);
    expect(screen.getByRole('button', { name: 'Live Ops' })).toHaveAttribute('aria-current', 'page');
    expect(screen.getByRole('button', { name: 'Call Map' })).not.toHaveAttribute('aria-current');

    expect(screen.queryByRole('button', { name: 'Incidents' })).not.toBeInTheDocument();
    rerender(<AppRail {...props} onOpenIncidents={vi.fn()} view="incidents" />);
    expect(screen.getByRole('button', { name: 'Incidents' })).toHaveAttribute('aria-current', 'page');

    rerender(<AppRail {...props} view="stats" />);
    expect(screen.getByRole('button', { name: 'Statistics' })).toHaveAttribute('aria-current', 'page');
  });
});
