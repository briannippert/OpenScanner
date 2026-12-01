import { describe, expect, it } from 'vitest';
import { ownsArrowKey, pickNext, type Box } from './spatialNav';

const box = (left: number, top: number, w = 100, h = 50): Box => ({ left, top, right: left + w, bottom: top + h });

describe('pickNext', () => {
  // A 3x2 grid of tiles, 100x50 with 20px gaps.
  //   [0] [1] [2]
  //   [3] [4] [5]
  const grid = [box(0, 0), box(120, 0), box(240, 0), box(0, 70), box(120, 70), box(240, 70)];

  it('moves to the adjacent tile in each direction', () => {
    const from = grid[4];
    const others = grid.filter((_, i) => i !== 4);
    const pick = (dir: Parameters<typeof pickNext>[2]) => grid.indexOf(others[pickNext(from, others, dir)]);
    expect(pick('up')).toBe(1);
    expect(pick('left')).toBe(3);
    expect(pick('right')).toBe(5);
  });

  it('returns -1 at an edge', () => {
    const others = grid.filter((_, i) => i !== 2);
    expect(pickNext(grid[2], others, 'right')).toBe(-1);
    expect(pickNext(grid[2], others, 'up')).toBe(-1);
  });

  it('prefers a straight line over a nearer diagonal', () => {
    const from = box(0, 0);
    const diagonal = box(110, 60); // close, but off to the side
    const straight = box(0, 200);  // further, directly below
    expect(pickNext(from, [diagonal, straight], 'down')).toBe(1);
  });

  it('treats an overlapping candidate as touching', () => {
    const card = box(0, 0, 300, 120);
    const buttonInside = box(200, 80, 80, 30);
    const below = box(0, 200, 300, 120);
    expect(pickNext(card, [buttonInside, below], 'down')).toBe(0);
  });
});

describe('ownsArrowKey', () => {
  it('lets text fields keep left/right but not up/down', () => {
    const input = document.createElement('input');
    expect(ownsArrowKey(input, 'left')).toBe(true);
    expect(ownsArrowKey(input, 'down')).toBe(false);
  });

  it('lets a slider keep only the arrows along its axis', () => {
    const el = document.createElement('span');
    el.setAttribute('role', 'slider');
    expect(ownsArrowKey(el, 'right')).toBe(true);
    expect(ownsArrowKey(el, 'up')).toBe(false);
    el.setAttribute('aria-orientation', 'vertical');
    expect(ownsArrowKey(el, 'up')).toBe(true);
    expect(ownsArrowKey(el, 'left')).toBe(false);
    const range = document.createElement('input');
    range.type = 'range';
    expect(ownsArrowKey(range, 'left')).toBe(true);
    expect(ownsArrowKey(range, 'down')).toBe(false);
  });

  it('lets tabs keep left/right and menus keep up/down', () => {
    const tab = document.createElement('button');
    tab.setAttribute('role', 'tab');
    expect(ownsArrowKey(tab, 'right')).toBe(true);
    expect(ownsArrowKey(tab, 'down')).toBe(false);
    const item = document.createElement('li');
    item.setAttribute('role', 'menuitem');
    expect(ownsArrowKey(item, 'down')).toBe(true);
    expect(ownsArrowKey(item, 'left')).toBe(false);
  });

  it('ignores plain buttons', () => {
    expect(ownsArrowKey(document.createElement('button'), 'up')).toBe(false);
    expect(ownsArrowKey(null, 'up')).toBe(false);
  });
});
