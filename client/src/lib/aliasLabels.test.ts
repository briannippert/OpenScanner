import { describe, expect, it } from 'vitest';
import { allRadiosAliased, type NameFor } from './aliasLabels';

const nameFor: NameFor = (kind, value) =>
  kind === 'SRC' && value === 101 ? 'Engine 1' :
  kind === 'SRC' && value === 202 ? 'Dispatch' : undefined;

describe('allRadiosAliased', () => {
  it('accepts a conversation when every radio has an alias', () => {
    expect(allRadiosAliased(nameFor, '101 → 202', null, 'Fire', 154.1)).toBe(true);
  });

  it('hides a mixed conversation and an unaliased single radio', () => {
    expect(allRadiosAliased(nameFor, '101 → 303', null, 'Fire', 154.1)).toBe(false);
    expect(allRadiosAliased(nameFor, null, 303, 'Fire', 154.1)).toBe(false);
  });
});
