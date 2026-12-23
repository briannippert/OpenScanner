import { describe, it, expect } from 'vitest';
import { customWindow, dayKey, parseDay } from './statsRange';

describe('customWindow', () => {
  it('covers whole local days, the last one included', () => {
    expect(customWindow('2026-03-01', '2026-03-03')).toEqual({ from: new Date(2026, 2, 1), to: new Date(2026, 2, 4) });
    expect(customWindow('2026-03-01', '2026-03-01')).toEqual({ from: new Date(2026, 2, 1), to: new Date(2026, 2, 2) });
  });

  it('explains what is wrong with a range it cannot ask for', () => {
    expect(customWindow('', '2026-03-01')).toEqual({ error: 'Choose a start and an end date.' });
    expect(customWindow('2026-03-02', '2026-03-01')).toEqual({ error: 'The end date is before the start date.' });
    expect(customWindow('2024-01-01', '2026-03-01')).toEqual({ error: 'Choose at most 366 days.' });
  });

  it('reads and writes date inputs in local time', () => {
    expect(dayKey(new Date(2026, 0, 5, 23, 59))).toBe('2026-01-05');
    expect(parseDay('2026-01-05')).toEqual(new Date(2026, 0, 5));
    expect(parseDay('5 Jan')).toBeNull();
  });
});
