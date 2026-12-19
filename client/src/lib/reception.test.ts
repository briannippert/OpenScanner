import { describe, expect, it } from 'vitest';
import type { Channel, ParallelChannelState, RadiosResponse, ScannerState } from '../types';
import { diagnose, diagnoseSilence, p25FailureRate, rateReception, type LiveMutes } from './reception';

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

  it('asks for missing Phase 2 system IDs, and does not suggest the Phase 1 filter', () => {
    const phase2: Channel = { ...channel, p25Phase: 2 };
    expect(ids(phase2, phase2)).toEqual(['system-ids']);
    const known = { ...phase2, p25Wacn: 'BEE00', p25SystemId: '2D1' };
    expect(ids(known, known)).toEqual([]);
    expect(diagnose(known, known, state(failing), radios('FastScan', 'Digital'))[0].fix)
      .toMatchObject({ channel: { p25Demodulation: 'auto' } });
  });

  it('explains why calls on a trunked system are missed', () => {
    const system: Channel = { ...channel, p25Trunking: true, p25Phase: 2 };
    const none: LiveMutes = { channels: [], scanMutes: [], mutedGroups: [] };
    const trunk = { isReceiving: true, calls: [], followed: 4, missed: 0, outsideFrequencies: [] };
    const found = (live: object, role: 'FastScan' | 'Hop' = 'FastScan') =>
      diagnoseSilence(system, system, none, 1, state({ trunk: { ...trunk, ...live } }), radios(role, 'Digital'));
    expect(ids(system, system)).toEqual([]);
    expect(found({})).toEqual([]);
    expect(found({ isReceiving: false }).map(f => f.id)).toEqual(['trunk-silent']);
    expect(found({}, 'Hop').map(f => f.id)).toEqual(['trunk-hop']);
    expect(found({ missed: 3, outsideFrequencies: [856, 857, 858, 859, 860] })[0].detail).toContain('859.0000 and 1 more MHz');
    expect(found({ missed: 1 })[0].title).toBe('1 call was not followed');
  });

  it('finds a weak signal, a wrong frequency and a tone that is not required', () => {
    expect(ids(channel, channel, state({ snrDb: 8, calibration: { samples: 30, offsetHz: -900, madHz: 20 } }))).toEqual(['weak', 'frequency']);
    const fm = { ...channel, mode: 'NFM', tone: '136.5' };
    expect(diagnose(fm, fm)[0].fix).toMatchObject({ channel: { ctcssHz: 136.5 } });
    expect(ids({ ...fm, ctcssHz: 136.5 }, fm)).toEqual([]);
  });
});

describe('a weak signal', () => {
  const weak = (gain: number, clipped?: number) =>
    diagnose(channel, channel, state({ snrDb: 9 }, clipped), radios('FastScan', 'Digital', gain))[0];
  it('suggests more gain only when there is room for it', () => {
    expect(weak(30).fix).toMatchObject({ radio: { patch: { gainDigital: 36 }, gain: { from: 30, to: 36 } } });
    expect(weak(0).fix).toBeUndefined();
    expect(weak(40).fix).toBeUndefined();
    expect(weak(30, 0.4).fix).toBeUndefined();
  });
});

it('mentions a required tone that nothing has opened', () => {
  const fm: Channel = { ...channel, mode: 'NFM', tone: '136.5', ctcssHz: 136.5 };
  expect(diagnose(fm, fm, state({}))[0]).toMatchObject({ id: 'tone-required', hint: true, fix: { channel: { ctcssHz: null } } });
  expect(ids(fm, fm, state({ snrDb: 30 }))).toEqual([]);
});

describe('diagnoseSilence', () => {
  const mutes = (c: Partial<Channel> = {}, group = 0, tags: string[] = []): LiveMutes => ({
    channels: [{ ...channel, groupId: 7, tag: 'Fire', ...c }], scanMutes: [{ id: 7, name: 'County', muted: group }], mutedGroups: tags,
  });
  const found = (c: Partial<Channel> = {}, m = mutes(), volume = 1, s?: ScannerState, r?: RadiosResponse) =>
    diagnoseSilence({ ...channel, ...c }, { ...channel, ...c }, m, volume, s, r);

  it('finds nothing on a channel that plays', () => expect(found()).toEqual([]));

  it('names the mute to turn off, one at a time', () => {
    expect(found({}, mutes({ muted: true, effectiveMuted: true }, 1))[0].fix).toMatchObject({ unmute: { id: 1 } });
    expect(found({}, mutes({ effectiveMuted: true }, 1))[0]).toMatchObject({ title: 'The County group is muted', fix: { unmute: 7 } });
    expect(found({}, mutes({ effectiveMuted: true }, 0, ['FIRE']))[0].fix).toMatchObject({ unmute: 'FIRE' });
  });

  it('finds a hold elsewhere, an avoided or unscanned channel, an SDR that is down and no volume', () => {
    const held = { manualHoldFrequency: 160 } as ScannerState;
    expect(found({}, mutes(), 0, held).map(f => f.id)).toEqual(['held', 'volume']);
    expect(found({}, mutes(), 1, { manualHoldFrequency: 155 } as ScannerState)).toEqual([]);
    expect(found({ avoid: true })[0].fix).toMatchObject({ channel: { avoid: false } });
    expect(found({ groupAvoid: true })[0].id).toBe('group-avoided');
    const unscanned = { devices: [], plan: { devices: [], unscannedChannelIds: [1] } } as unknown as RadiosResponse;
    expect(found({}, mutes(), 1, undefined, unscanned)[0].id).toBe('unscanned');
    const down = { devices: [{ id: 'A', label: 'Roof', isHardwareConnected: false }], parallelChannels: [{ channel, deviceId: 'A' }] } as unknown as ScannerState;
    expect(found({}, mutes(), 1, down)[0].title).toBe('Roof is not receiving');
  });
});

it('rates reception by its worse reading', () => {
  const rate = (live: object) => rateReception(live as ParallelChannelState);
  expect(rate({})).toBeNull();
  expect(rate({ snrDb: 30 })).toBe('Good');
  expect(rate({ snrDb: 30, quality: { checks: 100, errors: 6 } })).toBe('Fair');
  expect(rate({ snrDb: 9, quality: { checks: 100, errors: 1 } })).toBe('Poor');
});

describe('p25FailureRate', () => {
  it('needs enough checks and takes the worse kind', () => {
    expect(p25FailureRate({ checks: 5, errors: 5 })).toBeNull();
    expect(p25FailureRate({ checks: 50, errors: 5, ldu2Checks: 20, ldu2Errors: 10 })).toBe(0.5);
  });
});
