/**
 * Combines a list fetched from the server with entries that arrived live while the fetch was
 * in flight. Live entries win: they are newer than the response, which used to replace them
 * (dropping a call, or a transcript that came in during the load). Live entries the response
 * doesn't have go first, as the newest.
 */
export function mergeById<T extends { id: string | number }>(live: readonly T[], fetched: readonly T[], limit?: number): T[] {
  const byId = new Map(live.map(x => [x.id, x] as const));
  const merged = [
    ...live.filter(x => !fetched.some(f => f.id === x.id)),
    ...fetched.map(f => byId.get(f.id) ?? f),
  ];
  return limit == null ? merged : merged.slice(0, limit);
}
