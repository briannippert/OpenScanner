import { useSyncExternalStore } from 'react';

/**
 * Which dashboard layout this browser shows: the dense three-column "ops" view (the
 * default) or the original "classic" one. Stored per browser, like the volume, since a
 * wall display and a phone may want different layouts. Every open tab follows a change.
 */
export type DashboardLayout = 'ops' | 'classic';

const KEY = 'dashboardLayout';
const listeners = new Set<() => void>();

export function getDashboardLayout(): DashboardLayout {
  try {
    return localStorage.getItem(KEY) === 'classic' ? 'classic' : 'ops';
  } catch {
    return 'ops';
  }
}

export function setDashboardLayout(layout: DashboardLayout) {
  try { localStorage.setItem(KEY, layout); } catch { /* storage unavailable */ }
  listeners.forEach(l => l());
}

function subscribe(listener: () => void) {
  listeners.add(listener);
  const onStorage = (e: StorageEvent) => { if (e.key === KEY) listener(); };
  window.addEventListener('storage', onStorage);
  return () => {
    listeners.delete(listener);
    window.removeEventListener('storage', onStorage);
  };
}

export function useDashboardLayout(): [DashboardLayout, (layout: DashboardLayout) => void] {
  const layout = useSyncExternalStore(subscribe, getDashboardLayout, () => 'ops' as const);
  return [layout, setDashboardLayout];
}
