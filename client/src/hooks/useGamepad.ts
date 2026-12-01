import { useEffect, useRef } from 'react';

/**
 * Gamepad input for the Steam Deck page.
 *
 * Polls `navigator.getGamepads()` each animation frame and turns the "standard" mapping
 * into button events: one on press, then auto-repeat while a D-pad direction (or the
 * left stick, or a trigger) is held. In Game Mode the Deck's controls arrive here only
 * when the shortcut's Steam Input layout is "Gamepad"; with the default browser layout
 * they arrive as keys and mouse instead, which the page handles separately.
 */

export type PadButton =
  | 'a' | 'b' | 'x' | 'y'
  | 'lb' | 'rb' | 'lt' | 'rt'
  | 'view' | 'menu'
  | 'up' | 'down' | 'left' | 'right';

/** Standard-mapping button index → name. https://w3c.github.io/gamepad/#remapping */
const BUTTONS: [number, PadButton][] = [
  [0, 'a'], [1, 'b'], [2, 'x'], [3, 'y'],
  [4, 'lb'], [5, 'rb'], [6, 'lt'], [7, 'rt'],
  [8, 'view'], [9, 'menu'],
  [12, 'up'], [13, 'down'], [14, 'left'], [15, 'right'],
];

const REPEATS = new Set<PadButton>(['up', 'down', 'left', 'right', 'lt', 'rt']);
const STICK_THRESHOLD = 0.6;
const TRIGGER_THRESHOLD = 0.5;
export const REPEAT_DELAY_MS = 380;
export const REPEAT_INTERVAL_MS = 110;

/** The subset of the Gamepad interface the reader uses (so tests can fake it). */
export interface PadSnapshot {
  connected?: boolean;
  mapping?: string;
  buttons: ReadonlyArray<{ pressed: boolean; value: number }>;
  axes: ReadonlyArray<number>;
}

function heldButtons(pads: ReadonlyArray<PadSnapshot | null>): Set<PadButton> {
  const held = new Set<PadButton>();
  for (const pad of pads) {
    if (!pad || pad.connected === false) continue;
    for (const [i, name] of BUTTONS) {
      const b = pad.buttons[i];
      if (!b) continue;
      const isTrigger = name === 'lt' || name === 'rt';
      // Analog triggers report `pressed` at the slightest touch; require a real pull.
      if (isTrigger ? b.value >= TRIGGER_THRESHOLD : b.pressed) held.add(name);
    }
    // Left stick doubles as a D-pad.
    const [ax = 0, ay = 0] = pad.axes;
    if (ax <= -STICK_THRESHOLD) held.add('left');
    if (ax >= STICK_THRESHOLD) held.add('right');
    if (ay <= -STICK_THRESHOLD) held.add('up');
    if (ay >= STICK_THRESHOLD) held.add('down');
  }
  return held;
}

/**
 * Pure edge detector: feed it a gamepad snapshot and a timestamp; it returns the button
 * events to fire for this frame (presses plus auto-repeats).
 */
export function createPadReader() {
  /** Button → time of its next repeat (or Infinity if it does not repeat). */
  const down = new Map<PadButton, number>();
  return (pads: ReadonlyArray<PadSnapshot | null>, now: number): PadButton[] => {
    const held = heldButtons(pads);
    const fired: PadButton[] = [];
    for (const name of Array.from(down.keys())) {
      if (!held.has(name)) down.delete(name);
    }
    for (const name of held) {
      const next = down.get(name);
      if (next === undefined) {
        fired.push(name);
        down.set(name, REPEATS.has(name) ? now + REPEAT_DELAY_MS : Infinity);
      } else if (now >= next) {
        fired.push(name);
        down.set(name, now + REPEAT_INTERVAL_MS);
      }
    }
    return fired;
  };
}

/**
 * Calls `onButton` for each gamepad press (and repeat). The handler may change between
 * renders; the latest one is always used.
 */
export function useGamepad(onButton: (button: PadButton) => void, enabled = true) {
  const handlerRef = useRef(onButton);
  useEffect(() => { handlerRef.current = onButton; }, [onButton]);

  useEffect(() => {
    if (!enabled || typeof navigator.getGamepads !== 'function') return;
    const read = createPadReader();
    let frame = 0;
    let polling = false;

    const tick = (now: number) => {
      const pads = navigator.getGamepads();
      for (const b of read(pads as ReadonlyArray<PadSnapshot | null>, now)) handlerRef.current(b);
      frame = requestAnimationFrame(tick);
    };
    const start = () => {
      if (polling) return;
      polling = true;
      frame = requestAnimationFrame(tick);
    };
    // Chromium hides pads until one is used; once connected (or if one already is), poll.
    window.addEventListener('gamepadconnected', start);
    if (Array.from(navigator.getGamepads()).some(Boolean)) start();
    return () => {
      window.removeEventListener('gamepadconnected', start);
      cancelAnimationFrame(frame);
    };
  }, [enabled]);
}
