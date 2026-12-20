import { afterEach, describe, expect, it } from 'vitest';
import { callFromUrl, clearCallFromUrl } from './callLink';

describe('callLink', () => {
  afterEach(() => window.history.replaceState(null, '', '/'));

  it('reads the linked call, then removes only it from the URL', () => {
    window.history.replaceState(null, '', '/?call=log_1000&x=1');
    expect(callFromUrl()).toBe('log_1000');
    clearCallFromUrl();
    expect(callFromUrl()).toBeNull();
    expect(window.location.search).toBe('?x=1');
  });

  it('has no call without the parameter', () => {
    expect(callFromUrl()).toBeNull();
  });
});
