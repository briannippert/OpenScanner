import { describe, expect, it } from 'vitest';
import { parseCtcss } from './tones';

describe('parseCtcss', () => {
  it.each([['136.5', 136.5], [' 100.0 Hz', 100], ['PL 67.0', 67], ['151.4 PL', 151.4], ['250.3', 250.3]])('reads %s', (text, hz) =>
    expect(parseCtcss(text)).toBe(hz));
  it.each(['', undefined, 'D023', '023', '293 NAC', '59.9', '260.1', '136.55', 'CSQ'])('rejects %s', text =>
    expect(parseCtcss(text)).toBeNull());
});
