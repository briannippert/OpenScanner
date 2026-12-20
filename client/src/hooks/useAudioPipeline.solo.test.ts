import { act, renderHook } from '@testing-library/react';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { useAudioPipeline } from './useAudioPipeline';

vi.mock('../audio/opusStream', async (original) => ({
  ...(await original<typeof import('../audio/opusStream')>()),
  detectAudioCodec: async () => 'pcm',
}));

class FakeSocket {
  static OPEN = 1;
  static all: FakeSocket[] = [];
  readyState = 0;
  sent: string[] = [];
  onopen?: () => void;
  onclose?: () => void;
  url: string;
  constructor(url: string) { this.url = url; FakeSocket.all.push(this); }
  send(text: string) { this.sent.push(text); }
  close() {}
  open() { this.readyState = 1; this.onopen?.(); }
  drop() { this.readyState = 3; this.onclose?.(); }
}

const message = (channel: string | null) => JSON.stringify({ type: 'SOLO', channel });
const start = async (solo: string | null) => {
  const hook = renderHook((p: { solo: string | null }) => useAudioPipeline(1, p), { initialProps: { solo } });
  await act(async () => { await vi.advanceTimersByTimeAsync(0); });
  return hook;
};

beforeEach(() => { vi.useFakeTimers(); FakeSocket.all = []; vi.stubGlobal('WebSocket', FakeSocket); });
afterEach(() => { vi.useRealTimers(); vi.unstubAllGlobals(); });

it('switches on the open connection and asks again after reconnecting', async () => {
  const { rerender } = await start(null);
  const [first] = FakeSocket.all;
  expect(first.url).not.toContain('solo');
  first.open();
  expect(first.sent).toEqual([]);

  rerender({ solo: 'SDR:155.5' });
  expect(first.sent).toEqual([message('SDR:155.5')]);
  expect(FakeSocket.all).toHaveLength(1);

  first.drop();
  await act(async () => { await vi.advanceTimersByTimeAsync(3000); });
  expect(new URL(FakeSocket.all[1].url).searchParams.get('solo')).toBe('SDR:155.5');
});

it('catches up when the choice changes while connecting', async () => {
  const { rerender } = await start('SDR:155.5');
  const [socket] = FakeSocket.all;
  rerender({ solo: null });
  expect(socket.sent).toEqual([]);
  socket.open();
  expect(socket.sent).toEqual([message(null)]);
});
