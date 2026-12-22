import type { CallLog } from '../types';

const time = (c: { timestamp: string }) => Date.parse(c.timestamp.endsWith('Z') ? c.timestamp : `${c.timestamp}Z`);

/** The calls that can be played, oldest first. The list on screen is newest first. */
function inOrder(calls: readonly CallLog[]): CallLog[] {
  return calls.filter(c => c.audio_path).reverse().sort((a, b) => time(a) - time(b));
}

/**
 * The playable calls heard after `current`, oldest first. `current` may be missing from the list, because the filter
 * changed or it scrolled out: its time then decides.
 */
export function callsAfter(calls: readonly CallLog[], current: CallLog): CallLog[] {
  const ordered = inOrder(calls);
  const at = ordered.findIndex(c => c.id === current.id);
  return at >= 0 ? ordered.slice(at + 1) : ordered.filter(c => time(c) > time(current));
}

/** The playable call heard just before `current`. */
export function callBefore(calls: readonly CallLog[], current: CallLog): CallLog | undefined {
  const ordered = inOrder(calls);
  const at = ordered.findIndex(c => c.id === current.id);
  return at >= 0 ? ordered[at - 1] : ordered.filter(c => time(c) < time(current)).at(-1);
}

export const newestCall = (calls: readonly CallLog[]): CallLog | undefined => inOrder(calls).at(-1);
