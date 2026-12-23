import { typography } from '../../theme/tokens';

export const MONO = typography.mono;

/** "1 transmission", "1,284 transmissions". */
export const plural = (n: number, word: string) => `${Math.round(n).toLocaleString('en-US')} ${word}${Math.round(n) === 1 ? '' : 's'}`;
