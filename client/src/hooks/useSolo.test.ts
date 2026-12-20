import { act, renderHook } from '@testing-library/react';
import { beforeEach, expect, it } from 'vitest';
import type { Channel } from '../types';
import { soloKey } from '../lib/solo';
import { useSolo } from './useSolo';

const police = { id: 1, alphaTag: 'Police', frequency: 155.5 } as Channel;
const fire = { id: 2, alphaTag: 'Fire', frequency: 155.5, receiver: 'DM1701' } as Channel;
const render = (channels: Channel[]) => renderHook(({ list }) => useSolo(list), { initialProps: { list: channels } });

beforeEach(() => sessionStorage.clear());

it('solos one channel at a time and toggles off', () => {
  const { result } = render([police, fire]);
  act(() => result.current.toggleSolo(police));
  expect(soloKey(result.current.solo!)).toBe('SDR:155.5');
  act(() => result.current.toggleSolo(fire));
  expect(soloKey(result.current.solo!)).toBe('DM1701:155.5');
  act(() => result.current.toggleSolo(fire));
  expect(result.current.solo).toBeNull();
});

it('survives a reload, before the channels have loaded', () => {
  const first = render([police]);
  act(() => first.result.current.toggleSolo(police));
  first.unmount();
  const { result, rerender } = render([]);
  expect(result.current.solo?.alphaTag).toBe('Police');
  rerender({ list: [police] });
  expect(result.current.solo?.id).toBe(1);
});

it('follows edits and ends when the channel is deleted', () => {
  const { result, rerender } = render([police, fire]);
  act(() => result.current.toggleSolo(police));
  rerender({ list: [{ ...police, alphaTag: 'Sheriff', frequency: 156 }, fire] });
  expect(result.current.solo).toMatchObject({ alphaTag: 'Sheriff', frequency: 156 });
  rerender({ list: [fire] });
  expect(result.current.solo).toBeNull();
  expect(sessionStorage.getItem('soloChannel')).toBeNull();
});

it('ignores damaged storage', () => {
  sessionStorage.setItem('soloChannel', '{oops');
  expect(render([police]).result.current.solo).toBeNull();
});
