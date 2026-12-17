import { describe, it, expect } from 'vitest';
import { mergeById } from './mergeById';

describe('mergeById', () => {
  it('keeps entries that arrived live during the fetch, newest first', () => {
    const fetched = [{ id: '2', t: 'old' }, { id: '1', t: 'old' }];
    const live = [{ id: '3', t: 'live' }, { id: '2', t: 'transcribed' }];
    expect(mergeById(live, fetched)).toEqual([
      { id: '3', t: 'live' }, { id: '2', t: 'transcribed' }, { id: '1', t: 'old' },
    ]);
  });

  it('caps the result', () => {
    expect(mergeById([{ id: 'a' }], [{ id: 'b' }, { id: 'c' }], 2)).toEqual([{ id: 'a' }, { id: 'b' }]);
  });
});
