import { describe, it, expect } from 'vitest';
import { binHours, durationBucketLabel, formatCount, formatDuration, isHourly, makeSlots, niceMax, percentChange } from './stats';

describe('formatDuration', () => {
  it.each([
    [0, '0s'], [42, '42s'], [65, '1m 05s'], [3599, '59m 59s'],
    [3600, '1h 00m'], [11_520, '3h 12m'], [187_200, '2d 4h'],
  ])('%d seconds → %s', (seconds, expected) => {
    expect(formatDuration(seconds)).toBe(expected);
  });
});

describe('formatCount', () => {
  it.each([
    [0, '0'], [1284, '1,284'], [9999, '9,999'], [12_940, '12.9K'], [250_000, '250K'], [1_200_000, '1.2M'],
  ])('%d → %s', (n, expected) => {
    expect(formatCount(n)).toBe(expected);
  });
});

describe('niceMax', () => {
  it.each([[0, 1], [1, 1], [3, 5], [7, 10], [42, 50], [130, 200], [999, 1000]])('%d → %d', (max, expected) => {
    expect(niceMax(max)).toBe(expected);
  });
});

describe('makeSlots', () => {
  // Local-time constructors throughout, so the test holds in any time zone.
  it('gives one slot per local day, oldest first, including the partial first and last days', () => {
    const slots = makeSlots(new Date(2026, 0, 7, 15, 30), new Date(2026, 0, 14, 15, 30));
    expect(slots).toHaveLength(8);
    expect(slots[0]).toEqual(new Date(2026, 0, 7));
    expect(slots[7]).toEqual(new Date(2026, 0, 14));
  });

  it('gives hourly slots for a window of two days or less', () => {
    const slots = makeSlots(new Date(2026, 0, 13, 15, 30), new Date(2026, 0, 14, 15, 30));
    expect(slots).toHaveLength(25);
    expect(slots[0]).toEqual(new Date(2026, 0, 13, 15));
    expect(slots[24]).toEqual(new Date(2026, 0, 14, 15));
    expect(isHourly(new Date(2026, 0, 1), new Date(2026, 0, 3))).toBe(true);
    expect(isHourly(new Date(2026, 0, 1), new Date(2026, 0, 3, 1))).toBe(false);
  });

  it('adds no empty slot when the window ends on a boundary', () => {
    const slots = makeSlots(new Date(2026, 0, 1), new Date(2026, 0, 4));
    expect(slots).toEqual([new Date(2026, 0, 1), new Date(2026, 0, 2), new Date(2026, 0, 3)]);
  });
});

describe('binHours', () => {
  const at = (y: number, m: number, d: number, h: number, count: number) =>
    ({ hour: new Date(y, m, d, h).toISOString(), count });
  const slots = makeSlots(new Date(2026, 0, 7, 15, 30), new Date(2026, 0, 14, 15, 30));

  it('adds hours into their day, keeping empty days as zeros', () => {
    const counts = binHours(slots, [at(2026, 0, 14, 9, 3), at(2026, 0, 14, 13, 2), at(2026, 0, 12, 23, 7)], b => b.count);
    expect(counts).toEqual([0, 0, 0, 0, 0, 7, 0, 5]);
  });

  it('drops buckets outside the slots', () => {
    const counts = binHours(slots, [at(2025, 11, 1, 0, 50), at(2026, 0, 16, 0, 9)], b => b.count);
    expect(counts.reduce((n, c) => n + c, 0)).toBe(0);
  });

  it('shifts the previous window onto the current one', () => {
    const week = 7 * 86_400_000;
    const counts = binHours(slots, [at(2026, 0, 5, 12, 4)], b => b.count, week);
    expect(counts[5]).toBe(4);   // 5 Jan + 7 days = 12 Jan
  });
});

describe('percentChange', () => {
  it.each([[120, 100, 20], [50, 100, -50], [100, 100, 0], [5, 0, null], [5, undefined, null], [5, null, null]])(
    '%s vs %s → %s', (cur, prev, expected) => {
      expect(percentChange(cur as number, prev as number | null | undefined)).toBe(expected);
    });
});

describe('durationBucketLabel', () => {
  it.each([[0, 5, 'Under 5s'], [5, 15, '5–15s'], [30, 60, '30s–1m'], [60, 120, '1–2m'], [120, null, '2m+']])(
    '%d–%s → %s', (min, max, expected) => {
      expect(durationBucketLabel(min as number, max as number | null)).toBe(expected);
    });
});
