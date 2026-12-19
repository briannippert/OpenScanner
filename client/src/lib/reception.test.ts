import { describe, expect, it } from 'vitest';
import type { Channel, ParallelChannelState, RadiosResponse, ScannerState } from '../types';
import { diagnose, p25FailureRate } from './reception';

const channel: Channel = {
  id: 1, frequency: 155, alphaTag: 'Fire', description: '', license: '', type: 'RM', tone: '', mode: 'P25', tag: '', avoid: false,
  bandwidth: null, p25Demodulation: null,
};
const radios = (role: 'FastScan' | 'Hop', gainClass: 'Digital' | 'Mixed', gain = 0) => ({
  devices: [{ id: 'A', label: 'Roof', gainAnalog: 40, gainDigital: gain, gainMixed: 35 }],
  plan: { devices: [{ deviceId: 'A', role, gainClass, channelIds: [1] }] },
}) as unknown as RadiosResponse;
const state = (live: Partial<ParallelChannelState>, clippedPercent = 0) => ({
  devices: [{ id: 'A', label: 'Roof', clippedPercent }],
  parallelChannels: [{ channel, deviceId: 'A', ...live }],
}) as unknown as ScannerState;
const failing = { quality: { checks: 50, errors: 20 } };
const ids = (...args: Parameters<typeof diagnose>) => diagnose(...args).map(f => f.id);

describe('diagnose', () => {
  it('finds nothing wrong with clean readings, or with none', () => {
    expect(diagnose(channel, channel, state({ snrDb: 30, quality: { checks: 50, errors: 1 } }), radios('FastScan', 'Digital'))).toEqual([]);
    expect(diagnose(channel, channel)).toEqual([]);
  });

  it('blames an overload before the decoding, and lowers the gain in use', () => {
    const found = diagnose(channel, channel, state(failing, 18), radios('FastScan', 'Mixed'));
    expect(found.map(f => f.id)).toEqual(['overload', 'decoding']);
    expect(found[0].fix).toMatchObject({ radio: { id: 'A', patch: { gainMixed: 29 } } });
    expect(found[1].fix).toBeUndefined();
  });

  it('uses the gain for this kind of channel on a hopping SDR', () => {
    expect(diagnose(channel, channel, state({}, 18), radios('Hop', 'Mixed'))[0].fix)
      .toMatchObject({ radio: { patch: { gainDigital: 30 } } });
  });

  it('offers no lower gain when it is already low', () => {
    const [overload] = diagnose(channel, channel, state({}, 18), radios('FastScan', 'Digital', 4));
    expect(overload.fix).toBeUndefined();
    expect(overload.detail).toMatch(/attenuator/);
  });

  it('tries one P25 setting at a time', () => {
    const narrow: Channel = { ...channel, bandwidth: 'p25-narrow' };
    const both: Channel = { ...narrow, p25Demodulation: 'auto' };
    const fix = (c: Channel, saved = c) => diagnose(c, saved, state(failing), radios('FastScan', 'Digital'))[0];
    expect(fix(channel).fix).toMatchObject({ channel: { bandwidth: 'p25-narrow' } });
    // The readings are from before the edit, so they say nothing about it.
    expect(fix(narrow, channel).fix).toBeUndefined();
    expect(fix(narrow, channel).detail).toMatch(/Save/);
    expect(fix(narrow).fix).toMatchObject({ channel: { p25Demodulation: 'auto' } });
    expect(fix(both).fix).toBeUndefined();
  });

  it('finds a weak signal, a wrong frequency and a tone that is not required', () => {
    expect(ids(channel, channel, state({ snrDb: 8, calibration: { samples: 30, offsetHz: -900, madHz: 20 } }))).toEqual(['weak', 'frequency']);
    const fm = { ...channel, mode: 'NFM', tone: '136.5' };
    expect(diagnose(fm, fm)[0].fix).toMatchObject({ channel: { ctcssHz: 136.5 } });
    expect(ids({ ...fm, ctcssHz: 136.5 }, fm)).toEqual([]);
  });
});

describe('p25FailureRate', () => {
  it('needs enough checks and takes the worse kind', () => {
    expect(p25FailureRate({ checks: 5, errors: 5 })).toBeNull();
    expect(p25FailureRate({ checks: 50, errors: 5, ldu2Checks: 20, ldu2Errors: 10 })).toBe(0.5);
  });
});
