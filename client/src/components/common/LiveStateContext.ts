import { createContext } from 'react';
import type { ScannerState } from '../../types';

/**
 * The live scanner state, for a small part of a large dialog. It changes several times a second,
 * so only what reads it here re-renders, rather than everything a prop would pass through.
 */
export const LiveStateContext = createContext<ScannerState | undefined>(undefined);
