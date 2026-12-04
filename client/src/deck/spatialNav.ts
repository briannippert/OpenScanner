/**
 * Spatial focus navigation for the D-pad: move focus to the nearest focusable element
 * in the pressed direction. No library; the Deck page is small enough that scanning all
 * focusable elements on each press is cheap.
 */

export type Direction = 'up' | 'down' | 'left' | 'right';

export interface Box {
  left: number;
  top: number;
  right: number;
  bottom: number;
}

const FOCUSABLE = [
  'button:not([disabled])',
  'a[href]',
  'input:not([disabled]):not([type="hidden"])',
  'select:not([disabled])',
  'textarea:not([disabled])',
  '[tabindex]:not([tabindex="-1"])',
  '[role="button"]:not([aria-disabled="true"])',
  '[role="tab"]',
  '[role="option"]',
  '[role="menuitem"]',
  '[role="slider"]',
].join(',');

/**
 * Pick the best candidate in `dir` from `from`. Candidates must lie beyond `from` in that
 * direction; among them the score favours nearness along the axis and penalises sideways
 * drift, so a straight line wins over a closer diagonal. Returns -1 if nothing qualifies.
 */
export function pickNext(from: Box, candidates: Box[], dir: Direction): number {
  const fx = (from.left + from.right) / 2;
  const fy = (from.top + from.bottom) / 2;
  let best = -1;
  let bestScore = Infinity;
  candidates.forEach((c, i) => {
    const cx = (c.left + c.right) / 2;
    const cy = (c.top + c.bottom) / 2;
    let along: number;
    let across: number;
    switch (dir) {
      case 'right': along = c.left - from.right; across = overlapGap(from.top, from.bottom, c.top, c.bottom, fy, cy); if (cx <= fx) return; break;
      case 'left': along = from.left - c.right; across = overlapGap(from.top, from.bottom, c.top, c.bottom, fy, cy); if (cx >= fx) return; break;
      case 'down': along = c.top - from.bottom; across = overlapGap(from.left, from.right, c.left, c.right, fx, cx); if (cy <= fy) return; break;
      case 'up': along = from.top - c.bottom; across = overlapGap(from.left, from.right, c.left, c.right, fx, cx); if (cy >= fy) return; break;
    }
    // Overlapping boxes (e.g. a button inside a card) count as touching, not behind.
    along = Math.max(0, along);
    const score = along + across * 3;
    if (score < bestScore) {
      bestScore = score;
      best = i;
    }
  });
  return best;
}

/** Sideways distance: 0 when the two spans overlap, else the centre offset. */
function overlapGap(aStart: number, aEnd: number, bStart: number, bEnd: number, aMid: number, bMid: number): number {
  if (bStart < aEnd && bEnd > aStart) return 0;
  return Math.abs(aMid - bMid);
}

/** The element navigation is confined to: the topmost open modal, else the document. */
export function navigationScope(doc: Document = document): ParentNode {
  const modals = Array.from(doc.querySelectorAll<HTMLElement>('.MuiModal-root, [role="dialog"]'))
    .filter(m => m.getAttribute('aria-hidden') !== 'true' && !m.classList.contains('MuiModal-hidden'));
  return modals.length ? modals[modals.length - 1] : doc;
}

export function hasOpenModal(doc: Document = document): boolean {
  return navigationScope(doc) !== doc;
}

function isVisible(el: HTMLElement): boolean {
  const r = el.getBoundingClientRect();
  if (r.width === 0 || r.height === 0) return false;
  if (r.bottom < 0 || r.right < 0 || r.top > window.innerHeight || r.left > window.innerWidth) {
    // Off screen is fine if it sits inside a scroll container (it will be scrolled to);
    // anything else (e.g. a hidden tab panel) is not navigable.
    return !!el.closest('[data-deck-scroll]');
  }
  return el.closest('[aria-hidden="true"], [hidden], [inert]') === null;
}

export function focusableIn(scope: ParentNode): HTMLElement[] {
  return Array.from(scope.querySelectorAll<HTMLElement>(FOCUSABLE)).filter(isVisible);
}

/** Move focus one step in `dir`. Returns true if focus moved. */
export function moveFocus(dir: Direction, doc: Document = document): boolean {
  const scope = navigationScope(doc);
  const all = focusableIn(scope);
  if (!all.length) return false;
  const active = doc.activeElement as HTMLElement | null;
  const inScope = active && active !== doc.body && (scope === doc || (scope as HTMLElement).contains(active));
  let target: HTMLElement | undefined;
  if (!inScope) {
    // Start where the content is: a marked default, else the first control in <main>.
    target = all.find(el => el.hasAttribute('data-deck-autofocus'))
      ?? all.find(el => el.closest('main'))
      ?? all[0];
  } else {
    const others = all.filter(el => el !== active && !el.contains(active) && !active.contains(el));
    const i = pickNext(active.getBoundingClientRect(), others.map(el => el.getBoundingClientRect()), dir);
    target = i >= 0 ? others[i] : undefined;
  }
  if (!target) return false;
  target.focus({ preventScroll: true });
  target.scrollIntoView({ block: 'nearest', inline: 'nearest', behavior: 'smooth' });
  return true;
}

/** Press the focused control, as Enter/click would. */
export function activateFocused(doc: Document = document): boolean {
  const el = doc.activeElement as HTMLElement | null;
  if (!el || el === doc.body) {
    return moveFocus('down', doc);
  }
  if (el instanceof HTMLInputElement && (el.type === 'checkbox' || el.type === 'radio')) {
    el.click();
    return true;
  }
  if (el instanceof HTMLInputElement || el instanceof HTMLTextAreaElement || el instanceof HTMLSelectElement) {
    // Text fields already have focus; Steam's on-screen keyboard (Steam + X) types into them.
    return false;
  }
  el.click();
  return true;
}

/** Close the topmost dialog/menu as Escape would. Returns false if none was open. */
export function dismissTopmost(doc: Document = document): boolean {
  if (!hasOpenModal(doc)) return false;
  const target = (doc.activeElement as HTMLElement | null) ?? doc.body;
  target.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', code: 'Escape', bubbles: true, cancelable: true }));
  return true;
}

/**
 * True when the focused control handles this arrow itself (text fields, sliders, the
 * left/right keys in a tab strip, up/down in a menu or listbox), so spatial navigation
 * should stand aside.
 */
export function ownsArrowKey(el: Element | null, dir: Direction): boolean {
  if (!el) return false;
  const horizontal = dir === 'left' || dir === 'right';
  if (el instanceof HTMLTextAreaElement || el instanceof HTMLSelectElement) return true;
  if (el instanceof HTMLInputElement) {
    if (['button', 'checkbox', 'radio', 'submit'].includes(el.type)) return false;
    if (el.type === 'range') return el.getAttribute('aria-orientation') === 'vertical' ? !horizontal : horizontal;
    // A one-line field only uses left/right; up/down leave it.
    return horizontal;
  }
  const role = el.getAttribute('role');
  // A slider keeps the arrows along its own axis; the others leave it.
  if (role === 'slider') return (el.getAttribute('aria-orientation') === 'vertical') !== horizontal;
  if (role === 'tab') return horizontal;
  if (role === 'menuitem' || role === 'option') return !horizontal;
  return false;
}

const ARROW_KEY: Record<Direction, string> = { up: 'ArrowUp', down: 'ArrowDown', left: 'ArrowLeft', right: 'ArrowRight' };

/** Send an arrow key to the focused control (for gamepad input to sliders, tabs, menus). */
export function sendArrowKey(dir: Direction, doc: Document = document): void {
  const el = (doc.activeElement as HTMLElement | null) ?? doc.body;
  const key = ARROW_KEY[dir];
  el.dispatchEvent(new KeyboardEvent('keydown', { key, code: key, bubbles: true, cancelable: true }));
}

/** One D-pad step: let the focused control take it if it wants, else move focus. */
export function navigate(dir: Direction, doc: Document = document): void {
  if (ownsArrowKey(doc.activeElement, dir)) sendArrowKey(dir, doc);
  else moveFocus(dir, doc);
}
