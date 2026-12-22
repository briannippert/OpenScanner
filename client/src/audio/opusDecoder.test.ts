import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { createOpusDecoder, resetCodecDetection } from './opusStream';

const wasm = vi.hoisted(() => ({ fail: false, reset: vi.fn(), free: vi.fn(), channelData: [new Float32Array([1, 2, 3, 4])], samplesDecoded: 2 }));
vi.mock('opus-decoder', () => ({
  OpusDecoder: class {
    ready = wasm.fail ? Promise.reject(new Error('no wasm')) : Promise.resolve();
    decodeFrame = () => ({ channelData: wasm.channelData, samplesDecoded: wasm.samplesDecoded });
    reset = wasm.reset;
    free = wasm.free;
  },
}));

type Output = { numberOfChannels: number; numberOfFrames: number; copyTo: (b: Float32Array, o: { planeIndex: number }) => void; close: () => void };
let native: { init: { output: (d: Output) => void; error: (e: Error) => void }; state: string; configure: ReturnType<typeof vi.fn>; decode: ReturnType<typeof vi.fn>; reset: ReturnType<typeof vi.fn>; close: ReturnType<typeof vi.fn> };
function useNative(supported = true) {
  vi.stubGlobal('EncodedAudioChunk', class { constructor(init: object) { Object.assign(this, init); } });
  vi.stubGlobal('AudioDecoder', class {
    static isConfigSupported = async () => ({ supported });
    state = 'configured';
    configure = vi.fn(); decode = vi.fn(); reset = vi.fn();
    close = vi.fn(() => { this.state = 'closed'; });
    init: typeof native.init;
    constructor(init: typeof native.init) { this.init = init; native = this as unknown as typeof native; }
  });
}

beforeEach(() => { resetCodecDetection(); wasm.fail = false; wasm.samplesDecoded = 2; wasm.reset.mockClear(); wasm.free.mockClear(); });
afterEach(() => { vi.unstubAllGlobals(); });

it('decodes natively and frees every decoded frame, even when playing it fails', async () => {
  useNative();
  const onSamples = vi.fn();
  const decoder = (await createOpusDecoder(2, onSamples))!;
  decoder.decode(new ArrayBuffer(1));
  decoder.decode(new ArrayBuffer(1));
  expect(native.decode.mock.calls.map(([c]) => [c.type, c.timestamp])).toEqual([['key', 0], ['key', 20_000]]);

  const data = { numberOfChannels: 2, numberOfFrames: 1, copyTo: (b: Float32Array, o: { planeIndex: number }) => { b[0] = o.planeIndex + 1; }, close: vi.fn() };
  native.init.output(data);
  expect(onSamples).toHaveBeenCalledWith([new Float32Array([1]), new Float32Array([2])]);
  onSamples.mockImplementation(() => { throw new Error('player gone'); });
  expect(() => native.init.output(data)).toThrow();
  expect(data.close).toHaveBeenCalledTimes(2);
});

it('starts over on reset and closes once', async () => {
  useNative();
  const onError = vi.fn();
  const decoder = (await createOpusDecoder(1, vi.fn(), onError))!;
  decoder.decode(new ArrayBuffer(1));
  decoder.reset();
  decoder.decode(new ArrayBuffer(1));
  expect(native.decode.mock.lastCall![0].timestamp).toBe(0);
  expect(native.configure).toHaveBeenCalledTimes(2);
  native.reset.mockImplementation(() => { throw new Error('closed'); });
  decoder.reset();
  native.init.error(new Error('broken'));
  expect(onError).toHaveBeenCalledTimes(2);
  decoder.close();
  decoder.close();
  expect(native.close).toHaveBeenCalledOnce();
});

it('uses the wasm decoder otherwise, copying samples out of its reused buffers', async () => {
  useNative(false);
  const onSamples = vi.fn();
  const decoder = (await createOpusDecoder(1, onSamples))!;
  decoder.decode(new ArrayBuffer(1));
  const got = onSamples.mock.calls[0][0][0] as Float32Array;
  expect([...got]).toEqual([1, 2]);
  expect(got.buffer).not.toBe(wasm.channelData[0].buffer);
  wasm.samplesDecoded = 0;
  decoder.decode(new ArrayBuffer(1));
  expect(onSamples).toHaveBeenCalledOnce();
  decoder.reset();
  decoder.close();
  expect(wasm.reset).toHaveBeenCalled();
  expect(wasm.free).toHaveBeenCalled();
});

it('returns nothing, and says why, when no decoder works', async () => {
  wasm.fail = true;
  const onError = vi.fn();
  expect(await createOpusDecoder(1, vi.fn(), onError)).toBeNull();
  expect(onError).toHaveBeenCalledWith(expect.objectContaining({ message: 'no wasm' }));
});
