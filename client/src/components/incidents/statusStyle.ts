import { accent, status, text } from '../../theme/tokens';

/** "on_scene" as "On scene". */
export const pretty = (s?: string | null) => {
  const words = (s ?? '').replace(/_/g, ' ');
  return words.charAt(0).toUpperCase() + words.slice(1);
};

const COLORS: Record<string, string> = {
  dispatched: status.warn, en_route: status.info, transporting: status.info, on_scene: accent.main,
};

export const statusColor = (s?: string | null) => (s && COLORS[s]) || text.secondary;
