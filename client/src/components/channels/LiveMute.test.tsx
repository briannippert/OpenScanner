import { MuteContext } from './MuteContext';
import { fireEvent, render, screen } from '@testing-library/react';
import { expect, it, vi } from 'vitest';
import { TagMuteControls, MuteButton, MutedLabel } from './LiveMute';
import type { Channel } from '../../types';

it('distinguishes an inherited mute from an individual mute and groups tags ignoring case', () => {
  const channel = { id: 1, alphaTag: 'Dispatch', tag: ' Fire ', effectiveMuted: true } as Channel;
  const channels = [channel, { ...channel, id: 2, tag: 'fire' }];
  const changeMute = vi.fn();
  render(<MuteContext.Provider value={{ channels, scanMutes: [{ id: 7, name: 'County', muted: 0 }], mutedGroups: ['FIRE'], changeMute }}>
    <MuteButton channel={channel} /><MutedLabel channel={channel} /><TagMuteControls />
  </MuteContext.Provider>);
  const button = screen.getByRole('button', { name: /Mute Dispatch individually/ });
  expect(button.getAttribute('aria-pressed')).toBe('false');
  fireEvent.click(button);
  expect(changeMute).toHaveBeenCalledWith(channel);
  const group = screen.getByRole('button', { name: 'Fire (2)', pressed: true });
  fireEvent.click(group);
  expect(changeMute).toHaveBeenCalledWith('FIRE');
  fireEvent.click(screen.getByText('Unmute all'));
  expect(changeMute).toHaveBeenLastCalledWith();
});
