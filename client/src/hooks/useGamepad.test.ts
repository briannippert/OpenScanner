import { describe, expect, it } from 'vitest';
import { createPadReader, REPEAT_DELAY_MS, REPEAT_INTERVAL_MS, type PadSnapshot } from './useGamepad';

/** A standard-mapping pad with the given button indices held and stick position. */
function pad(held: number[] = [], axes: number[] = [0, 0], values: Record<number, number> = {}): PadSnapshot {
  return {
    connected: true,
    mapping: 'standard',
    buttons: Array.from({ length: 17 }, (_, i) => ({
      pressed: held.includes(i) || (values[i] ?? 0) > 0,
      value: values[i] ?? (held.includes(i) ? 1 : 0),
    })),
    axes,
  };
}

describe('createPadReader', () => {
  it('fires once per press, not while held', () => {
    const read = createPadReader();
    expect(read([pad([0])], 0)).toEqual(['a']);
    expect(read([pad([0])], 16)).toEqual([]);
    expect(read([pad([0])], 2000)).toEqual([]); // A does not repeat
    expect(read([pad()], 2016)).toEqual([]);
    expect(read([pad([0])], 2032)).toEqual(['a']);
  });

  it('auto-repeats a held D-pad direction', () => {
    const read = createPadReader();
    expect(read([pad([13])], 0)).toEqual(['down']);
    expect(read([pad([13])], REPEAT_DELAY_MS - 1)).toEqual([]);
    expect(read([pad([13])], REPEAT_DELAY_MS)).toEqual(['down']);
    expect(read([pad([13])], REPEAT_DELAY_MS + REPEAT_INTERVAL_MS - 1)).toEqual([]);
    expect(read([pad([13])], REPEAT_DELAY_MS + REPEAT_INTERVAL_MS)).toEqual(['down']);
  });

  it('maps the left stick to directions', () => {
    const read = createPadReader();
    expect(read([pad([], [0.9, 0])], 0)).toEqual(['right']);
    expect(read([pad([], [0.2, 0])], 16)).toEqual([]);
    expect(read([pad([], [0, -0.8])], 32)).toEqual(['up']);
  });

  it('needs a real pull on the analog triggers', () => {
    const read = createPadReader();
    expect(read([pad([], [0, 0], { 7: 0.1 })], 0)).toEqual([]);
    expect(read([pad([], [0, 0], { 7: 0.8 })], 16)).toEqual(['rt']);
  });

  it('ignores empty and disconnected slots', () => {
    const read = createPadReader();
    expect(read([null, { ...pad([0]), connected: false }], 0)).toEqual([]);
  });
});
