import { useSyncExternalStore } from 'react';

/**
 * A setting with a few fixed values, stored per browser like the volume, since a wall display
 * and a phone may want different ones. The first value is the default. Every open tab follows a change.
 */
export function browserChoice<T extends string>(key: string, values: readonly [T, ...T[]]): () => [T, (value: T) => void] {
  const listeners = new Set<() => void>();
  /** A choice the browser would not store (storage blocked or full): kept for this page load. */
  let unsaved: T | null = null;

  const get = (): T => {
    if (unsaved) return unsaved;
    try {
      const saved = localStorage.getItem(key);
      return values.find(v => v === saved) ?? values[0];
    } catch {
      return values[0];
    }
  };
  const set = (value: T) => {
    try {
      localStorage.setItem(key, value);
      unsaved = null;
    } catch {
      unsaved = value;
    }
    listeners.forEach(l => l());
  };
  const subscribe = (listener: () => void) => {
    listeners.add(listener);
    const onStorage = (e: StorageEvent) => { if (e.key === key) listener(); };
    window.addEventListener('storage', onStorage);
    return () => {
      listeners.delete(listener);
      window.removeEventListener('storage', onStorage);
    };
  };

  return function useBrowserChoice() {
    return [useSyncExternalStore(subscribe, get, () => values[0]), set];
  };
}
