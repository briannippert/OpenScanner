import { describe, expect, it } from 'vitest';
import src from '../../public/pcm-player-processor.js?raw';

const SR = 48000;
const QUANTUM = 128;

interface Player {
  port: { onmessage: (e: { data: unknown }) => void };
  process: (inputs: unknown, outputs: Float32Array[][]) => boolean;
}

/** Loads the worklet source with the AudioWorkletGlobalScope pieces it uses stubbed out. */
function loadPlayer(): Player {
  let Ctor: (new () => Player) | undefined;
  class AudioWorkletProcessor { port = { onmessage: (() => {}) as (e: unknown) => void }; }
  const registerProcessor = (_name: string, c: new () => Player) => { Ctor = c; };
  new Function('AudioWorkletProcessor', 'registerProcessor', 'sampleRate', src)(
    AudioWorkletProcessor, registerProcessor, SR);
  return new Ctor!();
}

function push(p: Player, samples: Float32Array) {
  p.port.onmessage({ data: { channels: [samples] } });
}

/** Runs `quanta` render quanta and returns the left channel, concatenated. */
function render(p: Player, quanta: number): number[] {
  const out: number[] = [];
  for (let q = 0; q < quanta; q++) {
    const l = new Float32Array(QUANTUM), r = new Float32Array(QUANTUM);
    p.process([], [[l, r]]);
    out.push(...l);
  }
  return out;
}

const constant = (n: number, v = 0.5) => new Float32Array(n).fill(v);
const maxStep = (xs: number[]) => xs.slice(1).reduce((m, x, i) => Math.max(m, Math.abs(x - xs[i])), 0);

describe('pcm-player worklet', () => {
  it('waits for the prime, then fades in rather than starting on a step', () => {
    const p = loadPlayer();
    push(p, constant(SR * 0.05)); // 50 ms: below the 100 ms prime
    expect(render(p, 4).every(x => x === 0)).toBe(true);

    push(p, constant(SR * 0.1));
    const out = render(p, 4);
    expect(out[0]).toBeLessThan(0.01);
    expect(maxStep(out)).toBeLessThan(0.01);   // a ramp, not a jump to 0.5
    expect(out[out.length - 1]).toBeCloseTo(0.5, 5);
  });

  it('fades out when the stream ends instead of stopping on a non-zero sample', () => {
    const p = loadPlayer();
    push(p, constant(SR * 0.12));
    const out = render(p, Math.ceil((SR * 0.2) / QUANTUM));

    expect(maxStep(out)).toBeLessThan(0.01);
    expect(out[out.length - 1]).toBe(0);
  });

  it('skips excess latency with a crossfade, not a jump', () => {
    const p = loadPlayer();
    // A ramp, so a hard skip would show up as a step far bigger than one sample's change.
    const n = SR * 0.7;
    const ramp = new Float32Array(n).map((_, i) => 0.2 + 0.6 * (i / n));
    push(p, ramp);
    const out = render(p, 40);

    // The skip moves ~0.55 s ahead in the ramp: visible in the level reached...
    expect(out[out.length - 1]).toBeGreaterThan(0.2 + 0.6 * 0.5);
    // ...but spread over a crossfade (at most one 128-sample quantum), never one ~0.33 step.
    expect(maxStep(out)).toBeLessThan(0.01);
  });
});
