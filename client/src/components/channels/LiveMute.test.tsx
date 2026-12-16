import { MuteContext } from './MuteContext';
import { fireEvent, render, screen } from '@testing-library/react';
import { expect, it, vi } from 'vitest';
import { GroupMenu, MuteButton, MutedLabel } from './LiveMute';
import type { Channel } from '../../types';

it('distinguishes an inherited mute from an individual mute and groups tags ignoring case', () => {
  const channel = { id: 1, alphaTag: 'Dispatch', tag: ' Fire ', effectiveMuted: true } as Channel;
  const channels = [channel, { ...channel, id: 2, tag: 'fire' }];
  const changeMute = vi.fn();
  render(<MuteContext.Provider value={{ channels, scanMutes: [{ id: 7, name: 'County', muted: 0 }], mutedGroups: ['FIRE'], changeMute }}>
    <MuteButton channel={channel} /><MutedLabel channel={channel} /><GroupMenu />
  </MuteContext.Provider>);
  const button = screen.getByRole('button', { name: /Mute Dispatch individually/ });
  expect(button.getAttribute('aria-pressed')).toBe('false');
  fireEvent.click(button);
  expect(changeMute).toHaveBeenCalledWith(channel);
  fireEvent.click(screen.getByRole('button', { name: /2 muted/ }));
  fireEvent.click(screen.getByRole('menuitemcheckbox', { name: /County/ }));
  expect(changeMute).toHaveBeenCalledWith(7);
  const group = screen.getByRole('menuitemcheckbox', { name: 'Tag · Fire (2)' });
  expect(group.getAttribute('aria-checked')).toBe('true');
  fireEvent.click(group);
  expect(changeMute).toHaveBeenCalledWith('FIRE');
  fireEvent.click(screen.getByText('Unmute all'));
  expect(changeMute).toHaveBeenLastCalledWith();
});
