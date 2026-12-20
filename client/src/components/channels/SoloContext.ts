import { createContext } from 'react';
import type { Channel } from '../../types';
import type { SoloedChannel } from '../../lib/solo';

interface Solo {
  solo: SoloedChannel | null;
  toggleSolo: (channel: Channel) => void;
  clearSolo: () => void;
}

export const SoloContext = createContext<Solo>({ solo: null, toggleSolo: () => {}, clearSolo: () => {} });
