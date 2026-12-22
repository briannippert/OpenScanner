import type { Channel, ParallelChannelState, ScannerState } from '../types';

/** A scanned channel as `/ws/control?state=compact` sends it: a saved channel by ID, any other in full. */
type CompactChannelState = Omit<ParallelChannelState, 'channel'> & { channel?: Channel; channelId?: number };

export type CompactScannerState = Omit<ScannerState, 'parallelChannels'> & { parallelChannels?: CompactChannelState[] | null };

type ChannelsById = ReadonlyMap<number | undefined, Channel>;

/** Fills in the scanned channels' settings. One whose settings haven't arrived yet is left out until they do. */
export function resolveChannels(state: CompactScannerState, channels: ChannelsById): ScannerState {
  return {
    ...state,
    parallelChannels: state.parallelChannels?.flatMap(p => {
      const channel = p.channel ?? channels.get(p.channelId);
      return channel ? [{ ...p, channel }] : [];
    }),
  };
}

/** The IDs of scanned channels that aren't in the list, or '' when all are. */
export const unknownChannels = (state: CompactScannerState, channels: ChannelsById): string =>
  (state.parallelChannels ?? []).filter(p => !p.channel && !channels.has(p.channelId)).map(p => p.channelId).join();
