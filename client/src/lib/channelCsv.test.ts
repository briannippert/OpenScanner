import { describe, expect, it } from 'vitest';
import { readCsv, writeCsv } from './channelCsv';

const header = 'frequency,alphaTag,mode';

describe('channel CSV', () => {
  it('round trips quoted text, line breaks, groups, priority, numeric zero and key arrays', () => {
    const rows = [
      { frequency: 155.125, alphaTag: 'Fire, "West"', description: 'First\r\nSecond', mode: 'DMR',
        groupName: 'Dispatch', highPriority: true, groupAvoid: false, dmrColorCode: 0,
        encryptionKeys: [{ type: 'test', keyId: 3, key: 'sample' }] },
      { frequency: 154.19, alphaTag: 'Fire', mode: 'NFM', ctcssHz: 136.5 },
      { frequency: 459, alphaTag: 'Fixed', mode: 'P25', bandwidth: 'p25-narrow', p25Demodulation: null },
      { frequency: 460, alphaTag: 'Police', mode: 'P25', avoid: false },
    ];
    expect(readCsv(writeCsv(rows))).toEqual(rows);
  });

  it('accepts reordered columns, a BOM, blank lines and mixed-case booleans', () => {
    expect(readCsv('\uFEFFmode,avoid,alphaTag,frequency\n\nFM,True,Fire,155\r')).toEqual([
      { mode: 'FM', avoid: true, alphaTag: 'Fire', frequency: 155 },
    ]);
  });

  it.each([
    ['frequency,mode', /headers/],
    [header + ',mode', /headers/],
    [header + ',unknown', /headers/],
    [header + '\n155,Fire', /number of fields/],
    [header + '\nInfinity,Fire,FM', /invalid frequency/],
    [header + ',highPriority\n155,Fire,FM,yes', /true or false/],
    [header + '\n155,"Fire,FM', /Unclosed/],
    [header + '\n155,"Fire"x,FM', /quoting/],
    [header + '\n155,Fi"re,FM', /quoting/],
    [header + ',encryptionKeys\n155,Fire,FM,invalid', /JSON/i],
  ] as const)('rejects malformed input %s', (input, error) => {
    expect(() => readCsv(input)).toThrow(error);
  });
});
