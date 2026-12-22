import { act, renderHook } from '@testing-library/react';
import { beforeEach, expect, it, vi } from 'vitest';
import type { CallLog } from '../types';
import { useCallQueue } from './useCallQueue';

const call = (n: number, extra: Partial<CallLog> = {}) => ({
  id: `c${n}`, timestamp: `2026-12-21T10:00:0${n}`, frequency: 155, alphaTag: 'PD', duration: 1, audio_path: `c${n}.wav`, ...extra,
}) as CallLog;
// Newest first, as the list shows them. c3 has no audio to play.
const calls = [call(5), call(4), call(3, { audio_path: undefined }), call(2), call(1)];

const play = vi.fn(async () => {});
const stopAudio = vi.fn();
const played = () => play.mock.calls.map(c => (c as unknown[])[0]);
beforeEach(() => { play.mockClear(); stopAudio.mockClear(); });

const setup = (list: CallLog[] = calls) => {
  const hook = renderHook((p: { playingId: string | null }) => useCallQueue(play, stopAudio, p.playingId), { initialProps: { playingId: null as string | null } });
  act(() => hook.result.current.setCalls(list));
  return { hook, q: () => hook.result.current, end: (ok = true) => { let more = false; act(() => { more = hook.result.current.onEnded(ok); }); return more; } };
};

it('plays every later call in the order they were heard, then stops', () => {
  const { q, end } = setup();
  act(() => q().playFrom(calls[4]));
  expect(q().remaining).toBe(3);
  expect(end()).toBe(true);
  expect(end()).toBe(true);
  expect(end()).toBe(true);
  expect(end()).toBe(false);
  expect(played()).toEqual(['c1', 'c2', 'c4', 'c5']);
  expect(q().playingAll).toBe(false);
});

it('picks up calls that arrive and keeps to a changed filter', () => {
  const { q, end } = setup();
  act(() => q().playFrom(calls[3]));
  act(() => q().setCalls([call(6), call(5)])); // c2, now playing, is no longer listed
  end(); end();
  expect(played()).toEqual(['c2', 'c5', 'c6']);
});

it('plays a single call without going on', () => {
  const { q, end } = setup();
  act(() => q().playOne('c1', 'c1.wav'));
  expect(end()).toBe(false);
  expect(played()).toEqual(['c1']);
});

it('passes over a recording that fails, but gives up after three in a row', () => {
  const list = [call(6), call(5), call(4), call(2), call(1)];
  const { q, end } = setup(list);
  act(() => q().playFrom(list[4]));
  expect(end(false)).toBe(true);
  expect(end(false)).toBe(true);
  expect(end(false)).toBe(false);
  expect(played()).toEqual(['c1', 'c2', 'c4']);
});

it('moves to the next and previous call, starting at the newest', () => {
  const { hook, q } = setup();
  act(() => q().playNext());
  hook.rerender({ playingId: 'c5' });
  act(() => q().playNext()); // nothing newer
  act(() => q().playPrevious());
  hook.rerender({ playingId: 'c4' });
  act(() => q().playPrevious());
  hook.rerender({ playingId: 'c2' });
  act(() => q().playNext());
  expect(played()).toEqual(['c5', 'c4', 'c2', 'c4']);
});

it('stops playing all when stopped', () => {
  const { q, end } = setup();
  act(() => q().playFrom(calls[4]));
  act(() => q().stop());
  expect(stopAudio).toHaveBeenCalledOnce();
  expect(end()).toBe(false);
});
