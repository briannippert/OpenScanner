import { describe, it, expect } from 'vitest';
import { chainLabel, srcLabel, tgLabel, type NameFor } from './aliasLabels';
import { planSummary, roleSummary } from './radios';
import { isAhead } from './versions';
import type { PlanDevice, SdrPlan } from '../types';

describe('alias labels', () => {
  const nameFor: NameFor = (kind, value, alphaTag) =>
    alphaTag === 'PD' ? ({ 'SRC:101': 'Car 1', 'TG:5': 'Patrol' } as Record<string, string>)[`${kind}:${value}`] : undefined;

  it('shows the alias, else the number, else ?', () => {
    expect(srcLabel(nameFor, 101, 'PD', 155.25)).toBe('Car 1');
    expect(srcLabel(nameFor, 102, 'PD', 155.25)).toBe('102');
    expect(srcLabel(nameFor, 101, 'Fire', 154.43)).toBe('101'); // aliases are per channel
    expect(srcLabel(null, 101, 'PD', 155.25)).toBe('101');
    expect(srcLabel(nameFor, null, 'PD', 155.25)).toBe('?');
    expect(tgLabel(nameFor, 5, 'PD', 155.25)).toBe('Patrol');
    expect(tgLabel(nameFor, undefined, 'PD', 155.25)).toBe('?');
  });

  it('maps every source in a speaker chain, whichever arrow it uses', () => {
    expect(chainLabel(nameFor, '101 → 102->101', 'PD', 155.25)).toBe('Car 1 → 102 → Car 1');
    expect(chainLabel(nameFor, 'unknown', 'PD', 155.25)).toBe('unknown');
  });
});

describe('radio plan summaries', () => {
  const device = (role: PlanDevice['role'], frequencies: number[], label = 'SDR 1'): PlanDevice => ({
    deviceId: label, label, role, frequencies, gainClass: 'Analog', gain: 0, spanMHz: 2.4,
    channelIds: frequencies.map((_, i) => i),
  });

  it('describes each role', () => {
    expect(roleSummary(undefined)).toBe('Idle: no channels assigned');
    expect(roleSummary(device('Idle', []))).toBe('Idle: no channels assigned');
    expect(roleSummary(device('Hop', [460.1]))).toBe('Hopping · 1 channel (one at a time)');
    expect(roleSummary(device('FastScan', [155.0]))).toBe('Fast scan 155.000 MHz');
    expect(roleSummary(device('FastScan', [156.2, 155.0, 155.5])))
      .toBe('Fast scan 155.000–156.200 MHz · 3 channels');
  });

  it('summarizes a plan', () => {
    const plan: SdrPlan = {
      totalChannels: 7, fastScanned: 5, scanned: 7, autoPlacedChannelIds: [], unscannedChannelIds: [8, 9],
      devices: [
        device('FastScan', [155.0, 155.5]),
        device('Hop', [460.1, 460.2], 'SDR 2'),
        device('Idle', [], 'SDR 3'),
      ],
    };
    expect(planSummary(plan)).toBe('5 of 7 channels fast-scanned across 2 SDRs · 2 hopping on SDR 2 · 2 not scanned');
    expect(planSummary({ ...plan, totalChannels: 1, fastScanned: 1, unscannedChannelIds: [], devices: [plan.devices[0]] }))
      .toBe('1 of 1 channel fast-scanned across 1 SDR');
  });
});

describe('isAhead', () => {
  it.each([
    ['0.1.71', 'v0.1.70', true],
    ['0.1.70', 'v0.1.70', false],
    ['0.1.70+abc123', 'v0.1.70', false], // build metadata ignored
    ['0.2.0-beta', '0.1.99', true],
    ['0.1.9', '0.1.10', false], // numeric, not string, comparison
    ['1.0', '0.9.9', true],
    ['1.0', '1.0.0', false],
  ])('%s ahead of %s → %s', (current, tag, expected) => {
    expect(isAhead(current, tag)).toBe(expected);
  });
});
