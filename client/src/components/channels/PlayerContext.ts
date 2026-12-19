import { createContext } from 'react';

interface Player {
  /** 0 to 1. */
  volume: number;
  act: (action: 'volume' | 'resume') => void;
}

/** This browser's player, for a channel's sound check. Absent where there is none. */
export const PlayerContext = createContext<Player | undefined>(undefined);
