import { describe, expect, it } from 'vitest';
import { connectedName, hasBoth, radioConnected, receiverLabeler, visibleChannels } from './receivers';
import type { Channel, ReceiverInfo, ScannerState } from '../types';

const both: ReceiverInfo = { name: 'DM-1701', isSdr: false, hasSdr: true, zones: [], zone: null };
const ch = (receiver?: Channel['receiver']) => ({ receiver } as Channel);
const state = (radio: boolean, sdr: boolean) => ({
  isHardwareConnected: radio || sdr,
  devices: [{ role: 'Radio', isHardwareConnected: radio }, { role: 'Hop', isHardwareConnected: sdr }],
} as ScannerState);

describe('receivers', () => {
  it('labels channels only when the list has both kinds', () => {
    expect(receiverLabeler([ch('DM1701'), ch('DM1701')])).toBeNull();
    expect(receiverLabeler([ch(), ch('SDR')])).toBeNull();
    const label = receiverLabeler([ch('DM1701'), ch()])!;
    expect([label(ch('DM1701')), label(ch())]).toEqual(['DM-1701', 'SDR']);
  });

  it('hides only radio channels while the radio is disconnected and restores them on reconnect', () => {
    const channels = [ch('DM1701'), ch('SDR'), ch()];
    expect(visibleChannels(channels, both, state(false, true))).toEqual(channels.slice(1));
    expect(visibleChannels(channels, both, state(true, true))).toEqual(channels);
    expect(visibleChannels(channels, { ...both, isSdr: true }, state(true, true))).toEqual(channels.slice(1));
    expect(visibleChannels(channels, { ...both, hasSdr: false }, state(false, false))).toEqual(channels.slice(1));
    expect(visibleChannels(channels, both, { isHardwareConnected: true } as ScannerState)).toEqual(channels.slice(1));
  });

  it('names what is connected', () => {
    expect(connectedName(both, state(true, true))).toBe('DM-1701 + SDR');
    expect(connectedName(both, state(false, true))).toBe('SDR');
    expect(connectedName(both, state(true, false))).toBe('DM-1701');
    expect(connectedName(both, state(false, false))).toBe('DM-1701 + SDR');
    expect(connectedName({ ...both, hasSdr: false }, state(true, false))).toBe('DM-1701');
  });

  it('tells the radio from the SDR beside it', () => {
    expect(radioConnected(state(false, true))).toBe(false);
    expect(radioConnected({ isHardwareConnected: true } as ScannerState)).toBe(true);
    expect(hasBoth({ ...both, isSdr: true })).toBe(false);
  });
});
