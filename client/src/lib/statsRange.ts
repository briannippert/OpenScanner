/** Time ranges for the Statistics page. */

export type RangeKey = '1' | '7' | '14' | '28' | 'custom';

export const PRESETS: { value: Exclude<RangeKey, 'custom'>; label: string; phrase: string; before: string }[] = [
  { value: '1', label: '24 hours', phrase: 'the last 24 hours', before: 'the 24 hours before' },
  { value: '7', label: '7 days', phrase: 'the last 7 days', before: 'the 7 days before' },
  { value: '14', label: '2 weeks', phrase: 'the last 2 weeks', before: 'the 2 weeks before' },
  { value: '28', label: '4 weeks', phrase: 'the last 4 weeks', before: 'the 4 weeks before' },
];

/** The longest custom range, in days; the server refuses more. */
export const MAX_CUSTOM_DAYS = 366;

/** A local calendar day as the yyyy-mm-dd a date input uses. */
export const dayKey = (d: Date) =>
  `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;

/** Parses a date input's yyyy-mm-dd as local midnight, or null. */
export const parseDay = (value: string): Date | null => {
  const m = /^(\d{4})-(\d{2})-(\d{2})$/.exec(value);
  if (!m) return null;
  const d = new Date(Number(m[1]), Number(m[2]) - 1, Number(m[3]));
  return isNaN(d.getTime()) ? null : d;
};

/**
 * A custom range of whole local days, first and last included, as [from, to):
 * from the first day's midnight to the midnight after the last. Null with a reason
 * when it can't be asked for.
 */
export function customWindow(start: string, end: string): { from: Date; to: Date } | { error: string } {
  const from = parseDay(start), last = parseDay(end);
  if (!from || !last) return { error: 'Choose a start and an end date.' };
  if (last < from) return { error: 'The end date is before the start date.' };
  const to = new Date(last.getFullYear(), last.getMonth(), last.getDate() + 1);
  if ((to.getTime() - from.getTime()) / 86_400_000 > MAX_CUSTOM_DAYS + 0.05) return { error: `Choose at most ${MAX_CUSTOM_DAYS} days.` };
  return { from, to };
}
