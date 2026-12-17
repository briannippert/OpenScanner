import { createContext } from 'react';
import type { MeaningFor } from '../../lib/tenCodes';

/** Resolves 10-codes for every transcript below it; without one, transcripts are plain text. */
export const TenCodeContext = createContext<MeaningFor | null>(null);
