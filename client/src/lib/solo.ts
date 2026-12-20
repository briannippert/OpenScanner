import type { Channel } from '../types';
import { isOnRadio } from './receivers';

/** What is remembered about the soloed channel: enough to ask for it before the channel list has loaded. */
export type SoloedChannel = Pick<Channel, 'id' | 'alphaTag' | 'frequency' | 'receiver'>;

/** How the server names a channel to solo: receiver and frequency in MHz. */
export const soloKey = (c: SoloedChannel): string => `${c.receiver === 'DM1701' ? 'DM1701' : 'SDR'}:${c.frequency}`;

export const toSoloed = (c: Channel): SoloedChannel =>
  ({ id: c.id, alphaTag: c.alphaTag, frequency: c.frequency, receiver: isOnRadio(c) ? 'DM1701' : 'SDR' });
