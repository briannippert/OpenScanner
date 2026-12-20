import { fireEvent, render, screen } from '@testing-library/react';
import { expect, it, vi } from 'vitest';
import type { Channel } from '../../types';
import { MuteContext } from './MuteContext';
import { SoloButton, SoloChip } from './Solo';
import { SoloContext } from './SoloContext';

const channel = { id: 1, alphaTag: 'Dispatch', frequency: 155.5 } as Channel;

it('shows which channel is soloed, warns when it is muted, and clears it', () => {
  const toggleSolo = vi.fn();
  const clearSolo = vi.fn();
  const ui = (solo: Channel | null, muted = false) => (
    <MuteContext.Provider value={{ channels: [{ ...channel, effectiveMuted: muted }], scanMutes: [], mutedGroups: [], changeMute: vi.fn() }}>
      <SoloContext.Provider value={{ solo, toggleSolo, clearSolo }}><SoloButton channel={channel} /><SoloChip /></SoloContext.Provider>
    </MuteContext.Provider>);
  const { rerender } = render(ui(null));
  expect(screen.queryByText(/Solo:/)).toBeNull();
  fireEvent.click(screen.getByRole('button', { name: 'Solo Dispatch' }));
  expect(toggleSolo).toHaveBeenCalledWith(channel);

  rerender(ui(channel));
  expect(screen.getByRole('button', { name: 'Stop soloing Dispatch' }).getAttribute('aria-pressed')).toBe('true');
  fireEvent.click(screen.getByText('Solo: Dispatch'));
  expect(clearSolo).toHaveBeenCalledOnce();

  rerender(ui(channel, true));
  expect(screen.getByText('Solo: Dispatch · MUTED')).toBeTruthy();
});
