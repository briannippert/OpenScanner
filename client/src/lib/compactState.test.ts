import { expect, it } from 'vitest';
import type { Channel } from '../types';
import { resolveChannels, unknownChannels, type CompactScannerState } from './compactState';

const channel = (id: number | undefined, alphaTag: string) => ({ id, alphaTag, frequency: 155 }) as Channel;
const live = { isActive: true, signalStrength: -20, isRecording: false };

it('fills in saved channels by ID, keeps full ones and leaves out unknown ones', () => {
  const pd = channel(1, 'PD');
  const followed = channel(undefined, 'Followed call');
  const state: CompactScannerState = {
    status: 'RECEIVING', signalStrength: 1,
    parallelChannels: [{ ...live, channelId: 1 }, { ...live, channel: followed }, { ...live, channelId: 9 }],
  };
  const channels = new Map([[1, pd]]);
  expect(resolveChannels(state, channels).parallelChannels!.map(p => p.channel)).toEqual([pd, followed]);
  expect(unknownChannels(state, channels)).toBe('9');
  expect(unknownChannels(state, new Map([[1, pd], [9, channel(9, 'New')]]))).toBe('');
});

it('leaves a state without scanned channels alone', () => {
  expect(resolveChannels({ status: 'IDLE', signalStrength: 0, parallelChannels: null }, new Map()).parallelChannels).toBeUndefined();
});
