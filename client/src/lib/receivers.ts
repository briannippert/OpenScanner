import type { Channel, ReceiverInfo, ScannerState } from '../types';

/** Whether a radio with its own channels and SDRs run together, so each channel belongs to one of them. */
export const hasBoth = (r: ReceiverInfo) => !r.isSdr && r.hasSdr;

export const isOnRadio = (c: Channel) => c.receiver === 'DM1701';

/** Radio-backed channels are visible only while that radio is connected. */
export function visibleChannels(channels: Channel[], receiver: ReceiverInfo, state: ScannerState): Channel[] {
  const connected = !receiver.isSdr && (receiver.hasSdr
    ? !!state.devices?.find(d => d.role === 'Radio')?.isHardwareConnected
    : !!state.isHardwareConnected);
  return connected ? channels : channels.filter(c => !isOnRadio(c));
}

/** What listens to each channel, as a short label; null while the list has only one receiver's channels. */
export function receiverLabeler(channels: Channel[]): ((c: Channel) => string) | null {
  const onRadio = channels.filter(isOnRadio).length;
  if (onRadio === 0 || onRadio === channels.length) return null;
  return c => (isOnRadio(c) ? 'DM-1701' : 'SDR');
}

/** Whether the radio itself is connected. With SDRs beside it, the scanner is connected when any of them is. */
export const radioConnected = (s: ScannerState) =>
  s.devices?.find(d => d.role === 'Radio')?.isHardwareConnected ?? s.isHardwareConnected;

/** The receivers to name in the header: those connected, or all when none is. */
export function connectedName(r: ReceiverInfo, s: ScannerState): string {
  if (!hasBoth(r)) return r.name;
  const sdr = !!s.devices?.some(d => d.role !== 'Radio' && d.isHardwareConnected);
  const radio = radioConnected(s);
  return sdr === radio ? `${r.name} + SDR` : sdr ? 'SDR' : r.name;
}
