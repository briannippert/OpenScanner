import type { ParallelChannelState, ScannerState } from '../types';
import { isOnRadio } from './receivers';

function format(db: number | null | undefined, handheld: boolean) {
  if (db == null || !Number.isFinite(db)) return '—';
  return `${db.toFixed(1)} ${handheld ? 'dBm' : 'dBFS'}`;
}

export function channelLevel(pc: ParallelChannelState) {
  const handheld = pc.deviceId === 'dm1701' || isOnRadio(pc.channel);
  // Older FastScan servers already send raw SDR power. Never infer RSSI from a meter.
  const db = pc.currentSignalDb === undefined && !handheld ? pc.signalStrength : pc.currentSignalDb;
  return format(db, handheld);
}

export function signalLevel(state: ScannerState) {
  const primary = state.parallelChannels?.find(pc => pc.isActive);
  if (primary) return channelLevel(primary);
  if (state.status !== 'RECEIVING' && state.status !== 'MONITORING') return '—';
  return format(state.currentSignalDb, state.deviceName === 'DM-1701' ||
    !!state.currentChannel && isOnRadio(state.currentChannel));
}
