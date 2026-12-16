import { createContext } from 'react';
import type { Channel } from '../../types';

export type ScanMute = { id: number; name: string; muted: number };

interface Mutes {
  channels: Channel[];
  scanMutes: ScanMute[];
  mutedGroups: string[];
  changeMute: (target?: Channel | string | number) => void;
}

export const MuteContext = createContext<Mutes>({ channels: [], scanMutes: [], mutedGroups: [], changeMute: () => {} });
