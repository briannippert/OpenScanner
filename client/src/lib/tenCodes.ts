import defaults from './tenCodes.json';
import type { Channel, TenCodeOverride } from '../types';

/**
 * 10-codes ("10-50") and what they mean. The lists ship with the app as a best guess: a state
 * with no list of its own uses the common one. The user's changes are kept on the server.
 */

/** The key of the common list, which every state falls back to. */
export const COMMON = 'ALL';

export const US_STATES: Record<string, string> = {
  AL: 'Alabama', AK: 'Alaska', AZ: 'Arizona', AR: 'Arkansas', CA: 'California', CO: 'Colorado', CT: 'Connecticut',
  DE: 'Delaware', DC: 'District of Columbia', FL: 'Florida', GA: 'Georgia', HI: 'Hawaii', ID: 'Idaho', IL: 'Illinois',
  IN: 'Indiana', IA: 'Iowa', KS: 'Kansas', KY: 'Kentucky', LA: 'Louisiana', ME: 'Maine', MD: 'Maryland',
  MA: 'Massachusetts', MI: 'Michigan', MN: 'Minnesota', MS: 'Mississippi', MO: 'Missouri', MT: 'Montana',
  NE: 'Nebraska', NV: 'Nevada', NH: 'New Hampshire', NJ: 'New Jersey', NM: 'New Mexico', NY: 'New York',
  NC: 'North Carolina', ND: 'North Dakota', OH: 'Ohio', OK: 'Oklahoma', OR: 'Oregon', PA: 'Pennsylvania',
  RI: 'Rhode Island', SC: 'South Carolina', SD: 'South Dakota', TN: 'Tennessee', TX: 'Texas', UT: 'Utah',
  VT: 'Vermont', VA: 'Virginia', WA: 'Washington', WV: 'West Virginia', WI: 'Wisconsin', WY: 'Wyoming',
};
const STATE_BY_NAME = new Map(Object.entries(US_STATES).map(([code, name]) => [name.toLowerCase(), code]));

/** "NH", "nh " or "New Hampshire" as "NH"; undefined when it isn't a state. */
export function stateCode(value?: string | null): string | undefined {
  const text = value?.trim();
  if (!text) return undefined;
  const upper = text.toUpperCase();
  return Object.hasOwn(US_STATES, upper) ? upper : STATE_BY_NAME.get(text.toLowerCase());
}

/* ------------------------------------------------------------------ lookup */

type CodeList = Record<string, string>;
const commonDefaults: CodeList = defaults.common;
const stateDefaults: Record<string, CodeList> = defaults.states;

/** The shipped list for a state (or {@link COMMON}) alone, without the fallback. */
const defaultsFor = (state: string): CodeList => (state === COMMON ? commonDefaults : stateDefaults[state] ?? {});

export type OverrideIndex = ReadonlyMap<string, TenCodeOverride>;
const overrideKey = (state: string, code: string) => `${state}|${code}`;
export const indexOverrides = (overrides: TenCodeOverride[]): OverrideIndex =>
  new Map(overrides.map(o => [overrideKey(o.state, o.code), o]));

/** The exact code in one list: the user's change, else the shipped meaning. '' when hidden. */
function inList(state: string, code: string, overrides: OverrideIndex): string | undefined {
  const changed = overrides.get(overrideKey(state, code));
  if (changed) return changed.hidden ? '' : changed.meaning;
  const list = defaultsFor(state);
  return Object.hasOwn(list, code) ? list[code] : undefined;
}

/**
 * What a code means in a state, else in the common list. A suffix nobody listed ("50F") falls
 * back to the plain code. Undefined when the code is unknown or hidden.
 */
export function tenCodeMeaning(code: string, state: string | undefined, overrides: OverrideIndex): string | undefined {
  const base = code.replace(/[A-Z]$/, '');
  for (const list of state ? [state, COMMON] : [COMMON]) {
    for (const spelling of base === code ? [code] : [code, base]) {
      const meaning = inList(list, spelling, overrides);
      if (meaning !== undefined) return meaning || undefined;
    }
  }
  return undefined;
}

export interface TenCodeRow {
  code: string;
  /** What this list shows now; '' when hidden. */
  meaning: string;
  hidden: boolean;
  /** The user changed, added or hid it in this list. */
  changed: boolean;
  /** Without the user's change there would still be a meaning to go back to. */
  hasDefault: boolean;
}

const codeOrder = (a: string, b: string) => parseInt(a, 10) - parseInt(b, 10) || a.localeCompare(b);

/** Every code that applies in a state, for the editor. */
export function tenCodeRows(state: string, overrides: OverrideIndex): TenCodeRow[] {
  const codes = new Set([...Object.keys(defaultsFor(state)), ...Object.keys(commonDefaults)]);
  for (const o of overrides.values()) if (o.state === state || o.state === COMMON) codes.add(o.code);
  return [...codes].sort(codeOrder).flatMap(code => {
    const own = overrides.get(overrideKey(state, code));
    const shipped = Object.hasOwn(defaultsFor(state), code)
      ? defaultsFor(state)[code]
      : state === COMMON ? undefined : inList(COMMON, code, overrides);
    if (!own && !shipped) return []; // hidden in the common list
    return [{
      code,
      meaning: own ? (own.hidden ? '' : own.meaning) : shipped!,
      hidden: !!own?.hidden,
      changed: !!own,
      hasDefault: !!shipped,
    }];
  });
}

/** What the user typed for a code ("10-04", "70l") as it is stored ("4", "70L"). */
export function normalizeCode(input: string): string | undefined {
  const m = /^(?:10[-\s])?\s*(\d{1,3})([a-z]?)$/i.exec(input.trim());
  return m ? `${Number(m[1])}${m[2].toUpperCase()}` : undefined;
}

/* ---------------------------------------------------------------- channels */

/** Resolves a code heard on a channel to its meaning. */
export type MeaningFor = (code: string, alphaTag: string | undefined, frequency: number) => string | undefined;

const channelKey = (frequency: number, alphaTag = '') => `${frequency.toFixed(4)}|${alphaTag}`;

/** Meanings by channel: its own state, else the default state, else the common list. */
export function meaningResolver(
  channels: Pick<Channel, 'frequency' | 'alphaTag' | 'state'>[], defaultState: string | undefined, overrides: OverrideIndex,
): MeaningFor {
  const states = new Map<string, string>();
  for (const c of channels) {
    const state = stateCode(c.state);
    if (!state) continue;
    states.set(channelKey(c.frequency, c.alphaTag), state);
    // A renamed channel's older calls still match by frequency.
    states.set(channelKey(c.frequency), state);
  }
  return (code, alphaTag, frequency) => tenCodeMeaning(
    code, states.get(channelKey(frequency, alphaTag)) ?? states.get(channelKey(frequency)) ?? defaultState, overrides,
  );
}

/* ---------------------------------------------------------------- matching */

const ONES = ['one', 'two', 'three', 'four', 'five', 'six', 'seven', 'eight', 'nine'];
const TEENS = ['ten', 'eleven', 'twelve', 'thirteen', 'fourteen', 'fifteen', 'sixteen', 'seventeen', 'eighteen', 'nineteen'];
const TENS = ['twenty', 'thirty', 'forty', 'fifty', 'sixty', 'seventy', 'eighty', 'ninety'];
const SPOKEN = `(?:${TENS.join('|')})(?:[-\\s](?:${ONES.join('|')}))?|${TEENS.join('|')}|${ONES.join('|')}`;

function spokenNumber(words: string): number {
  return words.toLowerCase().split(/[-\s]+/).reduce((sum, word) => sum
    + (TENS.includes(word) ? (TENS.indexOf(word) + 2) * 10 : TEENS.includes(word) ? TEENS.indexOf(word) + 10 : ONES.indexOf(word) + 1), 0);
}

// Not part of a longer number ("210-7", "2-10-7", "10-7-9", "10-4-26", "10-4.5") and not a
// quantity ("10-15 minutes").
const BEFORE = '(?<![\\w.:/$#]|\\d-)';
const AFTER = '(?![\\w:/]|-\\d|[.,]\\d|\\s*%|\\s+(?:feet|foot|ft|inch(?:es)?|yards?|miles?|mph|seconds?|secs?|minutes?|mins?|hours?|days?|weeks?|months?|years?|people|pounds?|lbs?|percent|degrees?|a\\.?m|p\\.?m)\\b)';
// Without the hyphen it may also be a time ("at ten thirty") or part of a list of digits.
const NOT_TIME = '(?<!\\b(?:at|about|around|by|until|till|since)\\s|\\d\\s)';
const TEN_CODE = new RegExp(
  `${BEFORE}(?:10-(\\d{1,3})([a-z])?|${NOT_TIME}(?:10\\s(\\d{1,3})([a-z])?|ten[-\\s](${SPOKEN})))${AFTER}`, 'gi');

// A suffix written apart from its code: "10-54 S", "10-54-S". Only a lone capital, and not the
// start of a sentence or name ("10-5 I'm out", "10-52 A man", "10-25 S Broadway", "10-4 U.S.").
const APART = /[-\s]([A-Z])(?![\w'’]|[-.]\w|\s+[A-Z])(?!(?<=[AI])\s+\w)/y;

export interface TextPart {
  text: string;
  /** Set on a 10-code: what follows "10-", e.g. "50". */
  code?: string;
  /** A letter written apart after the code, which may be its suffix: " S", making it "54S". */
  apart?: { text: string; code: string };
}

/** Splits a transcript into plain text and the 10-codes in it. */
export function splitTenCodes(text: string): TextPart[] {
  const parts: TextPart[] = [];
  let end = 0;
  for (const m of text.matchAll(TEN_CODE)) {
    if (m.index > end) parts.push({ text: text.slice(end, m.index) });
    const code = m[5] ? String(spokenNumber(m[5])) : `${Number(m[1] ?? m[3])}${(m[2] ?? m[4] ?? '').toUpperCase()}`;
    end = m.index + m[0].length;
    APART.lastIndex = end;
    const letter = /\d$/.test(code) ? APART.exec(text) : null;
    parts.push(letter ? { text: m[0], code, apart: { text: letter[0], code: code + letter[1] } } : { text: m[0], code });
    if (letter) end += letter[0].length;
  }
  if (end < text.length) parts.push({ text: text.slice(end) });
  return parts;
}
