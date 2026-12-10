import { useSyncExternalStore } from 'react';

const KEY = 'hideIncompleteRadioIds';
const listeners = new Set<() => void>();
let unsaved: boolean | null = null;

function getSnapshot(): boolean {
  if (unsaved !== null) return unsaved;
  try { return localStorage.getItem(KEY) === 'true'; }
  catch { return false; }
}

function subscribe(listener: () => void) {
  listeners.add(listener);
  const onStorage = (event: StorageEvent) => { if (event.key === KEY) listener(); };
  window.addEventListener('storage', onStorage);
  return () => {
    listeners.delete(listener);
    window.removeEventListener('storage', onStorage);
  };
}

export function setHideIncompleteRadioIds(value: boolean) {
  try { localStorage.setItem(KEY, String(value)); unsaved = null; }
  catch { unsaved = value; }
  listeners.forEach(listener => listener());
}

export function useHideIncompleteRadioIds(): [boolean, (value: boolean) => void] {
  return [useSyncExternalStore(subscribe, getSnapshot, () => false), setHideIncompleteRadioIds];
}
