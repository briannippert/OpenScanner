import { describe, it, expect } from 'vitest';
import { scopeFromUrl, scopeParams, scopeToSearch } from './callScope';

describe('callScope', () => {
  it('round-trips through the URL', () => {
    const scope = { label: 'County Fire · the last 7 days', channel: 'County Fire', frequency: 154.43, since: '2026-03-01T00:00:00.000Z', until: '2026-03-08T00:00:00.000Z' };
    const search = scopeToSearch(scope);
    expect(search.startsWith('?scope=')).toBe(true);
    expect(scopeFromUrl(search)).toEqual({ ...scope, talkgroup: undefined, source: undefined });
  });

  it('keeps numeric IDs as numbers', () => {
    expect(scopeFromUrl(scopeToSearch({ label: 'Radio 101', frequency: 155, source: 101 }))).toMatchObject({ frequency: 155, source: 101 });
  });

  it('ignores a URL without a slice, or one that filters nothing', () => {
    expect(scopeFromUrl('?call=abc')).toBeNull();
    expect(scopeFromUrl('?scope=Everything')).toBeNull();
    expect(scopeFromUrl('?scope=Bad&frequency=abc')).toBeNull();
  });

  it('gives the API filters', () => {
    expect(scopeParams({ label: 'x', channel: 'PD', talkgroup: 7 })).toEqual({
      channel: 'PD', frequency: undefined, talkgroup: 7, source: undefined, since: undefined, until: undefined,
    });
  });
});
