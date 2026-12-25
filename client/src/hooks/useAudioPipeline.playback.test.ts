import { act, renderHook } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { FakeSocket } from '../test/fakeSocket';
import { MUTED_GRACE_MS, useAudioPipeline } from './useAudioPipeline';

const opus = vi.hoisted(() => ({ codec: 'pcm', create: vi.fn() }));
vi.mock('../audio/opusStream', async (original) => ({
  ...(await original<typeof import('../audio/opusStream')>()),
  detectAudioCodec: async () => opus.codec,
  createOpusDecoder: opus.create,
}));

class FakeSource {
  buffer: FakeBuffer | null = null;
  playbackRate = { value: 1 };
  onended: (() => void) | null = null;
  startedWith: number[] = [];
  stopped = false;
  connect() {}
  start(...args: number[]) { this.startedWith = args; }
  stop() { this.stopped = true; this.onended?.(); }
}
class FakeBuffer {
  data: Float32Array[];
  duration: number;
  numberOfChannels: number;
  sampleRate: number;
  constructor(channels: number, frames: number, rate: number) {
    this.numberOfChannels = channels;
    this.sampleRate = rate;
    this.duration = frames / rate;
    this.data = Array.from({ length: channels }, () => new Float32Array(frames));
  }
  getChannelData(i: number) { return this.data[i]; }
  copyToChannel(from: Float32Array, i: number) { this.data[i].set(from); }
}
let sources: FakeSource[];
let decodeFails: boolean;
const gain = { value: 0, setTargetAtTime: vi.fn() };
const node = () => ({ connect() {}, frequency: { value: 0 } });
class FakeContext {
  state = 'running';
  currentTime = 0;
  destination = {};
  audioWorklet?: { addModule: () => Promise<void> };
  resume = vi.fn(async () => { this.state = 'running'; });
  createGain = () => ({ ...node(), gain, context: this });
  createBiquadFilter = node;
  createAnalyser = node;
  createBuffer = (c: number, f: number, r: number) => new FakeBuffer(c, f, r);
  createBufferSource = () => { const s = new FakeSource(); sources.push(s); return s; };
  decodeAudioData = async () => { if (decodeFails) throw new Error('bad file'); return new FakeBuffer(1, 80_000, 8000); }; // ten seconds
}
let ctx: FakeContext;
let status: number;
/** Holds back recordings until released, when set. */
let gate: Promise<void> | null;

beforeEach(() => {
  sources = [];
  decodeFails = false;
  status = 200;
  gate = null;
  ctx = new FakeContext();
  opus.codec = 'pcm';
  opus.create.mockReset();
  gain.setTargetAtTime.mockClear();
  FakeSocket.all = [];
  window.audioCtx = ctx as unknown as AudioContext;
  vi.stubGlobal('WebSocket', FakeSocket);
  vi.stubGlobal('fetch', vi.fn(async (_url: string, init: RequestInit) => {
    await gate;
    if (init.signal?.aborted) throw new DOMException('Aborted', 'AbortError');
    return new Response(new Int16Array(16_000), { status });
  }));
  vi.spyOn(console, 'error').mockImplementation(() => {});
});
afterEach(() => { delete window.audioCtx; vi.unstubAllGlobals(); vi.restoreAllMocks(); });

const settle = () => act(async () => { await new Promise(r => setTimeout(r)); });
function start(onEnded = vi.fn(() => false), live = false) {
  const hook = renderHook((p: { volume: number }) => useAudioPipeline(p.volume, { live, onEnded }), { initialProps: { volume: 0.5 } });
  return { hook, a: () => hook.result.current, onEnded };
}
const play = async (a: () => ReturnType<typeof useAudioPipeline>, id = 'c1', file = `${id}.wav`, ...rest: [number?, string?, boolean?]) =>
  act(async () => { await a().playRawAudio(id, file, ...rest); });

describe('playing a recording', () => {
  it('plays, pauses where it was, seeks and carries on', async () => {
    const { a } = start();
    await play(a, 'c1', 'c1.wav', 10, 'PD');
    expect(a()).toMatchObject({ playingId: 'c1', isPaused: false, nowPlaying: { label: 'PD', duration: 10 } });
    expect(sources[0].startedWith).toEqual([0, 0]);

    ctx.currentTime = 4;
    expect(a().getPosition()).toBe(4);
    act(() => a().togglePause());
    ctx.currentTime = 9;
    expect(a().isPaused).toBe(true);
    expect(a().getPosition()).toBe(4);
    expect(a().playingId).toBe('c1'); // stopping the source to pause is not the end of the clip

    act(() => a().seek(7));
    expect(sources).toHaveLength(1);
    act(() => a().togglePause());
    expect(sources[1].startedWith).toEqual([0, 7]);
    act(() => a().seek(99));
    expect(sources[2].startedWith).toEqual([0, 10]);
  });

  it('keeps its place when the speed changes', async () => {
    const { a } = start();
    await play(a);
    ctx.currentTime = 2;
    act(() => a().setRate(2));
    expect(sources[0].playbackRate.value).toBe(2);
    ctx.currentTime = 4;
    expect(a().getPosition()).toBe(6); // 2 s at 1×, then 2 s at 2×
    await play(a, 'c2');
    expect(sources[1].playbackRate.value).toBe(2);
  });

  it('stops when the playing clip is clicked again', async () => {
    const { a } = start();
    await play(a);
    await play(a);
    expect(a().playingId).toBeNull();
    expect(sources[0].stopped).toBe(true);
  });

  it('plays only the last of two quick clicks', async () => {
    let release = () => {};
    gate = new Promise(r => { release = r; });
    const { a } = start();
    let first!: Promise<void>, second!: Promise<void>;
    act(() => { first = a().playRawAudio('c1', 'c1.wav'); });
    act(() => { second = a().playRawAudio('c2', 'c2.wav'); });
    release();
    await act(async () => { await Promise.all([first, second]); });
    expect(a().playingId).toBe('c2');
    expect(sources).toHaveLength(1);
  });

  it('waits when pause is pressed before the clip has loaded', async () => {
    let release = () => {};
    gate = new Promise(r => { release = r; });
    const { a } = start();
    let loading!: Promise<void>;
    act(() => { loading = a().playRawAudio('c1', 'c1.wav'); });
    await settle();
    act(() => a().togglePause());
    release();
    await act(async () => { await loading; });
    expect(a()).toMatchObject({ playingId: 'c1', isPaused: true });
    expect(sources).toHaveLength(0);
    act(() => a().togglePause());
    expect(sources[0].startedWith).toEqual([0, 0]);
  });

  it.each([[2, 8000], [16_000 / 48_000, 48_000]])('works out the rate of a raw file lasting %f s', async (duration, rate) => {
    const { a } = start();
    await play(a, 'c1', 'c1.raw', duration);
    expect(sources[0].buffer!.sampleRate).toBe(rate);
  });
});

describe('the end of a recording', () => {
  it('closes the player when nothing follows', async () => {
    const { a, onEnded } = start();
    await play(a);
    act(() => sources[0].onended!());
    expect(onEnded).toHaveBeenCalledWith(true);
    expect(a().playingId).toBeNull();
  });

  it('keeps the player on screen when another follows', async () => {
    const { a } = start(vi.fn(() => true));
    await play(a);
    act(() => sources[0].onended!());
    expect(a().playingId).toBe('c1');
    await play(a, 'c1', 'c1.wav', undefined, undefined, true); // moving on never toggles off
    expect(a().playingId).toBe('c1');
    expect(sources).toHaveLength(2);
  });

  it.each(['missing', 'damaged'])('reports a %s recording and closes the player', async (how) => {
    if (how === 'missing') status = 404; else decodeFails = true;
    const { a, onEnded } = start();
    await play(a);
    expect(onEnded).toHaveBeenCalledExactlyOnceWith(false);
    expect(a().playingId).toBeNull();
  });
});

it('follows the volume, leaving the saved level to the header', async () => {
  const { hook } = start();
  await play(() => hook.result.current);
  hook.rerender({ volume: 0.2 });
  expect(gain.setTargetAtTime).toHaveBeenLastCalledWith(0.2, 0, 0.05);
  expect(localStorage.getItem('scannerVolume')).toBeNull();
});

describe('live audio', () => {
  const format = (codec: string, channels: number) => FakeSocket.last().message('AUDIO_FORMAT', { codec, channels, sampleRate: 48_000 });
  async function live() {
    const s = start(undefined, true);
    await settle();
    act(() => { window.dispatchEvent(new Event('click')); });
    await settle();
    return s;
  }

  it('splits stereo into its channels and queues frames back to back', async () => {
    await live();
    format('pcm_s16le', 2);
    const frame = new Int16Array([16384, -16384, 16384, -16384]).buffer;
    FakeSocket.last().raw(frame);
    FakeSocket.last().raw(frame);
    expect(sources).toHaveLength(2);
    expect(sources[0].buffer!.data.map(c => [...c])).toEqual([[0.5, 0.5], [-0.5, -0.5]]);
    expect(sources[1].startedWith[0]).toBeCloseTo(sources[0].startedWith[0] + 2 / 48_000, 8);
  });

  it('drops a burst rather than falling behind', async () => {
    await live();
    format('pcm_s16le', 1);
    for (let i = 0; i < 10; i++) FakeSocket.last().raw(new Int16Array(9600).buffer); // two seconds
    expect(sources.length).toBeLessThan(5);
    expect(sources.at(-1)!.startedWith[0]).toBeLessThanOrEqual(0.6 + 1e-6);
  });

  it('ignores audio while the page is hidden', async () => {
    await live();
    const hidden = vi.spyOn(document, 'visibilityState', 'get').mockReturnValue('hidden');
    document.dispatchEvent(new Event('visibilitychange'));
    FakeSocket.last().raw(new Int16Array(4).buffer);
    expect(sources).toHaveLength(0);
    hidden.mockReturnValue('visible');
    document.dispatchEvent(new Event('visibilitychange'));
    FakeSocket.last().raw(new Int16Array(4).buffer);
    expect(sources).toHaveLength(1);
  });

  it('hands frames to the worklet where there is one', async () => {
    const postMessage = vi.fn();
    ctx.audioWorklet = { addModule: async () => {} };
    vi.stubGlobal('AudioWorkletNode', class { port = { postMessage }; connect() {} });
    await live();
    format('pcm_s16le', 1);
    FakeSocket.last().raw(new Int16Array(4).buffer);
    expect(postMessage).toHaveBeenLastCalledWith({ channels: [new Float32Array(4)] }, [expect.any(ArrayBuffer)]);
    expect(sources).toHaveLength(0);
  });

  it('decodes Opus in order, including frames that came before the decoder was ready', async () => {
    opus.codec = 'opus';
    const decoder = { decode: vi.fn(), reset: vi.fn(), close: vi.fn() };
    let ready: (d: typeof decoder) => void = () => {};
    opus.create.mockReturnValue(new Promise(r => { ready = r; }));
    await live();
    expect(FakeSocket.last().url).toContain('codec=opus,pcm');
    format('opus', 1);
    const [a, b, c] = [1, 2, 3].map(n => new ArrayBuffer(n));
    FakeSocket.last().raw(a);
    FakeSocket.last().raw(b);
    ready(decoder);
    await settle();
    FakeSocket.last().raw(c);
    expect(decoder.decode.mock.calls.map(([x]) => (x as ArrayBuffer).byteLength)).toEqual([1, 2, 3]);

    act(() => opus.create.mock.calls[0][1]([new Float32Array(3)]));
    expect(sources).toHaveLength(1);
    format('opus', 1); // the same format again marks a new stream
    expect(decoder.reset).toHaveBeenCalled();
    format('pcm_s16le', 1);
    expect(decoder.close).toHaveBeenCalled();
  });

  it('asks for plain audio when Opus cannot be decoded', async () => {
    opus.codec = 'opus';
    opus.create.mockResolvedValue(null);
    const { hook } = await live();
    format('opus', 1);
    await settle();
    expect(FakeSocket.last().closed).toBe(true);
    vi.useFakeTimers();
    FakeSocket.last().drop();
    await vi.advanceTimersByTimeAsync(3000);
    vi.useRealTimers();
    expect(FakeSocket.all).toHaveLength(2);
    expect(FakeSocket.last().url).toContain('codec=pcm');
    hook.unmount();
    expect(FakeSocket.last().closed).toBe(true);
  });
});

describe('muting', () => {
  beforeEach(() => { vi.useFakeTimers(); });
  afterEach(() => { vi.useRealTimers(); });
  const wait = (ms = 0) => act(async () => { await vi.advanceTimersByTimeAsync(ms); });
  async function open(volume: number) {
    const hook = renderHook((p: { volume: number }) => useAudioPipeline(p.volume), { initialProps: { volume } });
    await wait();
    return { hook, setVolume: async (v: number) => { hook.rerender({ volume: v }); await wait(); } };
  }

  it('drops the live stream after a moment and brings it back at once', async () => {
    const { setVolume } = await open(0.5);
    await setVolume(0);
    await wait(MUTED_GRACE_MS - 100);
    expect(FakeSocket.last().closed).toBe(false);
    await wait(200);
    expect(FakeSocket.last().closed).toBe(true);
    FakeSocket.last().drop();
    await wait(60_000);
    expect(FakeSocket.all).toHaveLength(1); // stays away while muted

    await setVolume(0.5);
    expect(FakeSocket.all).toHaveLength(2);
    expect(FakeSocket.last().closed).toBe(false);
  });

  it('keeps the stream when the volume only passes through zero', async () => {
    const { setVolume } = await open(0.5);
    await setVolume(0);
    await wait(1000);
    await setVolume(0.3);
    await wait(MUTED_GRACE_MS * 2);
    expect(FakeSocket.all).toHaveLength(1);
    expect(FakeSocket.last().closed).toBe(false);
  });

  it('does not connect at all when the page opens muted', async () => {
    const { setVolume } = await open(0);
    await wait(60_000);
    expect(FakeSocket.all).toHaveLength(0);
    await setVolume(1);
    expect(FakeSocket.all).toHaveLength(1);
  });

  it('is not upset by the old connection closing late', async () => {
    const { setVolume } = await open(0.5);
    act(() => { window.dispatchEvent(new Event('click')); });
    await wait();
    const old = FakeSocket.last();
    await setVolume(0);
    await wait(MUTED_GRACE_MS);
    await setVolume(0.5);
    FakeSocket.last().message('AUDIO_FORMAT', { codec: 'pcm_s16le', channels: 2 });
    old.drop();
    old.raw(new Int16Array(4).buffer);
    await wait(3000);
    expect(FakeSocket.all).toHaveLength(2);
    expect(sources).toHaveLength(0);
    FakeSocket.last().raw(new Int16Array(4).buffer);
    expect(sources[0].buffer!.numberOfChannels).toBe(2);
  });

  it('still plays recordings', async () => {
    const { hook } = await open(0);
    await act(async () => { await hook.result.current.playRawAudio('c1', 'c1.wav'); });
    expect(hook.result.current.playingId).toBe('c1');
  });
});
