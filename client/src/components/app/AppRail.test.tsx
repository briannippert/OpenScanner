import { beforeEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, within } from '@testing-library/react';
import AppRail from './AppRail';

const props = {
  isFullscreen: false,
  onToggleFullscreen: vi.fn(),
  onOpenFireTones: vi.fn(),
  onOpenSettings: vi.fn(),
  onOpenStats: vi.fn(),
  onOpenAliases: vi.fn(),
};

describe('AppRail', () => {
  beforeEach(() => localStorage.clear());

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
});
