/** Whether a running version is newer than a release tag (dotted numbers, 'v' and suffixes ignored). */
export const isAhead = (current: string, tag: string): boolean => {
  const parse = (v: string) => v.replace(/^v/i, '').split(/[+-]/)[0].split('.').map(n => parseInt(n, 10) || 0);
  const c = parse(current);
  const t = parse(tag);
  for (let i = 0; i < Math.max(c.length, t.length); i++) {
    const d = (c[i] ?? 0) - (t[i] ?? 0);
    if (d !== 0) return d > 0;
  }
  return false;
};
