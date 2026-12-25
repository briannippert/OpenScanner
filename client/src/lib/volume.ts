const VOLUME_KEY = 'scannerVolume';
const PRE_MUTE_KEY = 'scannerVolumeBeforeMute';

function read(key: string): number {
  try { return parseFloat(localStorage.getItem(key) ?? ''); } catch { return NaN; }
}
function write(key: string, volume: number) {
  try { localStorage.setItem(key, String(volume)); } catch { /* storage unavailable */ }
}
const audible = (v: number) => v > 0 && v <= 1;

export const saveVolume = (volume: number) => write(VOLUME_KEY, volume);
export const savePreMuteVolume = (volume: number) => write(PRE_MUTE_KEY, volume);

/** The level unmuting returns to. */
export function preMuteVolume(): number {
  const v = read(PRE_MUTE_KEY);
  return audible(v) ? v : 1;
}

/** The header's level, or the level it had before it was muted. Never silent. */
export function unmutedVolume(): number {
  const v = read(VOLUME_KEY);
  if (audible(v)) return v;
  return v === 0 ? preMuteVolume() : 1;
}
