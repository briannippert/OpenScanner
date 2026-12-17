import { describe, expect, it } from 'vitest';
import defaults from './tenCodes.json';
import {
  COMMON, US_STATES, indexOverrides, meaningResolver, normalizeCode, splitTenCodes, stateCode, tenCodeMeaning, tenCodeRows,
} from './tenCodes';

const codesIn = (text: string) => splitTenCodes(text).flatMap(p => (p.code ? [p.code] : []));
const none = indexOverrides([]);

describe('splitTenCodes', () => {
  it.each([
    ['10-4.', ['4']],
    ['Copy, 10-8, 10-7 out.', ['8', '7']],
    ['Unit 23 10-8', ['8']],
    ['10 50 on Route 28', ['50']],
    ['10-04', ['4']],
    ['Ten-four, show me ten twenty-eight', ['4', '28']],
    ['a 10-70l and a 10-52A', ['70L', '52A']],
    ['10-2-S, Pam', ['2']],
  ])('finds the codes in %j', (text, codes) => expect(codesIn(text)).toEqual(codes));

  it.each([
    '104', '210-7. Go ahead.', '2-10-7', 'He was only 10-7-9', '603-10-4', '10-4-26', '10-4.5', '10/4', '110-4', '$10-20',
    "I'll be here for 10-15 minutes", 'about 10-15 feet up', '10-15%', 'back at 10 45', 'at ten thirty', '10 minutes', 'often four',
    '5 10 4', '10-1504', 'ten people',
  ])('finds none in %j', text => expect(codesIn(text)).toEqual([]));

  it('keeps the text intact', () => {
    const text = 'Copy. 10-8, going 10-7 at HQ.';
    expect(splitTenCodes(text).map(p => p.text).join('')).toBe(text);
    const apart = 'For 10-54 S, then 10-5.';
    expect(splitTenCodes(apart).map(p => p.text + (p.apart?.text ?? '')).join('')).toBe(apart);
    expect(splitTenCodes('')).toEqual([]);
  });
});

describe('a suffix written apart', () => {
  const apart = (text: string) => splitTenCodes(text).find(p => p.code)?.apart?.code;
  it.each([
    ['they reported 10-54 S threats', '54S'], ['threats of 10-54 S, where', '54S'], ['10-54-S statements', '54S'], ['a 10-52 A.', '52A'],
  ])('is read in %j', (text, code) => expect(apart(text)).toBe(code));
  it.each([
    "10-5 I'm out", '10-2 I think', '10-52 A man broke in', '10-25 S Broadway', '10-4 U.S. mail', '10-4-D-1', '10-54 so', '10-54 Salem', '10-70L S',
  ])('is not read in %j', text => expect(apart(text)).toBeUndefined());
});

describe('states', () => {
  it('accepts a code or a name', () => {
    expect(stateCode('nh ')).toBe('NH');
    expect(stateCode('New Hampshire')).toBe('NH');
    expect(stateCode('Salem')).toBeUndefined();
    expect(stateCode('constructor')).toBeUndefined();
    expect(stateCode(null)).toBeUndefined();
  });

  it('uses the channel, then the default state, then the common list', () => {
    const channels = [
      { frequency: 155.0325, alphaTag: 'Salem Police', state: 'NH' },
      { frequency: 482.4625, alphaTag: 'Methuen Police', state: 'Massachusetts' },
      { frequency: 155.34, alphaTag: 'VMED28', state: null },
    ];
    const withDefault = meaningResolver(channels, 'NH', none);
    expect(withDefault('5', 'Salem Police', 155.0325)).toBe('Message received');
    expect(withDefault('5', 'Methuen Police', 482.4625)).toBe('Relay message');
    expect(withDefault('5', 'VMED28', 155.34)).toBe('Message received');
    expect(withDefault('5', 'An older name', 482.4625)).toBe('Relay message');
    expect(meaningResolver(channels, undefined, none)('5', 'VMED28', 155.34)).toBe('Relay message');
  });
});

describe('meanings', () => {
  it('looks in the state, then the common list', () => {
    expect(tenCodeMeaning('50', 'NH', none)).toBe('Homicide');
    expect(tenCodeMeaning('50', 'TX', none)).toBe('Traffic accident');
    expect(tenCodeMeaning('0', 'NH', none)).toBe('Use caution');
    expect(tenCodeMeaning('500', 'NH', none)).toBeUndefined();
  });

  it('falls back from an unlisted suffix to the plain code', () => {
    expect(tenCodeMeaning('54S', 'NH', none)).toBe('Suicide');
    expect(tenCodeMeaning('50F', 'NH', none)).toBe('Homicide');
  });

  it('prefers the user\'s changes', () => {
    const overrides = indexOverrides([
      { state: 'NH', code: '50', meaning: 'Accident', hidden: false },
      { state: 'NH', code: '4', meaning: '', hidden: true },
      { state: COMMON, code: '0', meaning: 'Deceased', hidden: false },
      { state: COMMON, code: '50', meaning: 'Crash', hidden: false },
    ]);
    expect(tenCodeMeaning('50', 'NH', overrides)).toBe('Accident');
    expect(tenCodeMeaning('50', 'TX', overrides)).toBe('Crash');
    expect(tenCodeMeaning('0', 'NH', overrides)).toBe('Deceased');
    // Hidden in the state: the common meaning must not show instead.
    expect(tenCodeMeaning('4', 'NH', overrides)).toBeUndefined();
  });

  it('lists a state\'s codes in order, with what can be reset', () => {
    const rows = tenCodeRows('NH', indexOverrides([
      { state: 'NH', code: '4', meaning: '', hidden: true },
      { state: 'NH', code: '200', meaning: 'Drugs', hidden: false },
    ]));
    expect(rows.slice(0, 2).map(r => r.code)).toEqual(['0', '1']);
    expect(rows.find(r => r.code === '4')).toEqual({ code: '4', meaning: '', hidden: true, changed: true, hasDefault: true });
    expect(rows.at(-1)).toEqual({ code: '200', meaning: 'Drugs', hidden: false, changed: true, hasDefault: false });
  });

  it('normalizes typed codes', () => {
    expect(normalizeCode('10-04')).toBe('4');
    expect(normalizeCode(' 70l')).toBe('70L');
    expect(normalizeCode('10')).toBe('10');
    expect(normalizeCode('four')).toBeUndefined();
  });
});

describe('the shipped lists', () => {
  it('use known states, stored code spellings and non-empty meanings', () => {
    expect(Object.keys(US_STATES)).toHaveLength(51);
    for (const state of Object.keys(defaults.states)) expect(US_STATES).toHaveProperty(state);
    for (const list of [defaults.common, ...Object.values(defaults.states)]) {
      for (const [code, meaning] of Object.entries(list)) {
        expect(normalizeCode(code)).toBe(code);
        expect(meaning.trim()).toBe(meaning);
        expect(meaning).not.toBe('');
      }
    }
  });
});
