import { afterEach, expect, it } from 'vitest';
import { shortcutFor } from './shortcuts';

afterEach(() => { document.body.innerHTML = ''; });
const press = (key: string, html = '<button></button>', init: KeyboardEventInit = {}) => {
  document.body.innerHTML = html;
  let action: string | undefined;
  const listen = (e: KeyboardEvent) => { action = shortcutFor(e); };
  window.addEventListener('keydown', listen);
  document.body.firstElementChild!.dispatchEvent(new KeyboardEvent('keydown', { key, bubbles: true, ...init }));
  window.removeEventListener('keydown', listen);
  return action;
};

it('maps keys to actions, with caps lock on too', () => {
  expect(press('h')).toBe('hold');
  expect(press('N')).toBe('next');
  expect(press('?', undefined, { shiftKey: true })).toBe('help');
  expect(press('x')).toBeUndefined();
  expect(press('m', '<input type="range">')).toBe('mute');
});

it('stays out of the way of typing, other shortcuts, menus and dialogs', () => {
  expect(press('h', '<input>')).toBeUndefined();
  expect(press('h', '<textarea></textarea>')).toBeUndefined();
  expect(press('h', '<div role="combobox"></div>')).toBeUndefined();
  expect(press('s', undefined, { ctrlKey: true })).toBeUndefined();
  expect(press('s', undefined, { repeat: true })).toBeUndefined();
  expect(press('s', '<button></button><div role="dialog"></div>')).toBeUndefined();
  expect(press('s', '<button></button><div role="menu"></div>')).toBeUndefined();
});
