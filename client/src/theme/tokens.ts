/**
 * Design tokens for OpenScanner.
 *
 * Single source of truth for color, spacing, radius, typography and motion.
 * The MUI theme (theme.ts), component `sx` props and index.css all read from
 * here so there is exactly one place to change the look. Structured so a light
 * theme could be layered on later without touching component code.
 */

/** Dark neutral elevation ramp — obsidian slate for Option A dispatch console. */
export const surface = {
  /** App background, behind everything. */
  base: '#0B0E14',
  /** Default panel/card background. */
  surface: '#121721',
  /** Raised surfaces (headers, hovered rows, popovers). */
  raised: '#181F2C',
  /** Highest elevation (menus, active/selected). */
  overlay: '#1E2738',
  /** Hairline dividers and card borders. */
  border: '#1F2937',
  /** Slightly brighter border for hover/focus affordance. */
  borderStrong: '#2E3B4E',
} as const;

/** Signal green — surgical emerald reserved for live RF/audio. */
export const accent = {
  main: '#2EE58B',
  bright: '#5EFFAF',
  dim: '#1CA965',
  /** Translucent emerald for glows / selected backgrounds. */
  glow: 'rgba(46, 229, 139, 0.14)',
} as const;

/** Semantic status colors. */
export const status = {
  info: '#38BDF8', // cyan
  warn: '#F59E0B', // amber
  error: '#EF4444', // crimson
  success: accent.main,
  muted: '#64748B',
} as const;

export const text = {
  primary: '#EDF2F7',
  secondary: '#94A3B8',
  disabled: '#64748B',
  /** On top of the accent color (green buttons etc.). */
  onAccent: '#04120a',
} as const;

/** 8px base spacing scale (MUI spacing unit stays 8). */
export const spacing = {
  unit: 8,
  /** Per-depth indent for the transmission-log tree. */
  treeIndent: 2.25,
} as const;

export const radius = {
  sm: 7,
  md: 10,
  lg: 14,
  pill: 999,
} as const;

export const typography = {
  mono: '"Roboto Mono", ui-monospace, SFMono-Regular, Menlo, monospace',
  sans: '"Inter", system-ui, -apple-system, "Segoe UI", Roboto, Helvetica, Arial, sans-serif',
} as const;

export const shadow = {
  card: '0 1px 2px rgba(0,0,0,0.4)',
  raised: '0 4px 16px rgba(0,0,0,0.5)',
  overlay: '0 12px 32px rgba(0,0,0,0.6)',
  /** Green glow for the live/active hero readout. */
  accentGlow: `0 0 0 1px ${accent.glow}, 0 0 24px ${accent.glow}`,
} as const;

export const motion = {
  fast: '120ms',
  base: '200ms',
  slow: '320ms',
  easing: 'cubic-bezier(0.4, 0, 0.2, 1)',
} as const;
