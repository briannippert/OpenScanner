import { beforeEach, expect, it } from 'vitest';
import { savePreMuteVolume, saveVolume, unmutedVolume } from './volume';

beforeEach(() => localStorage.clear());

it('uses the header volume', () => {
  expect(unmutedVolume()).toBe(1);
  saveVolume(0.3);
  expect(unmutedVolume()).toBe(0.3);
});

it('uses the level from before the mute while the header is muted', () => {
  saveVolume(0);
  expect(unmutedVolume()).toBe(1);
  savePreMuteVolume(0.4);
  expect(unmutedVolume()).toBe(0.4);
});
