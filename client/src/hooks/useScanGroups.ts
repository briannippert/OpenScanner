import { useEffect, useState } from 'react';

export type ScanGroup = { id: number; name: string; avoid: boolean };
export const groupsChanged = 'scan-groups-changed';
const endpoint = '/api/scan-groups';

// The dashboard and open manager share a request, but a mutation must start a fresh one.
let pending: Promise<ScanGroup[]> | undefined;

function loadGroups() {
  if (pending) return pending;
  const request = fetch(endpoint).then(async response => {
    if (!response.ok) throw new Error();
    const groups = await response.json();
    if (!Array.isArray(groups)) throw new Error();
    return groups as ScanGroup[];
  }).finally(() => {
    if (pending === request) pending = undefined;
  });
  pending = request;
  return request;
}

export function notifyGroupsChanged() {
  pending = undefined;
  window.dispatchEvent(new Event(groupsChanged));
}

export function useScanGroups(enabled = true) {
  const [groups, setGroups] = useState<ScanGroup[]>([]);
  const [groupError, setGroupError] = useState('');

  useEffect(() => {
    if (!enabled) return;
    let revision = 0;
    const refresh = async () => {
      const current = ++revision;
      try {
        const data = await loadGroups();
        if (current !== revision) return;
        setGroups(data);
        setGroupError('');
      } catch {
        if (current === revision) setGroupError('Could not load scan groups.');
      }
    };
    void refresh();
    window.addEventListener(groupsChanged, refresh);
    return () => {
      revision++;
      window.removeEventListener(groupsChanged, refresh);
    };
  }, [enabled]);

  async function changeGroup(method: 'POST' | 'PUT' | 'DELETE', group?: ScanGroup, name?: string) {
    try {
      const response = await fetch(group ? `${endpoint}/${group.id}` : endpoint, {
        method,
        headers: { 'Content-Type': 'application/json' },
        body: method === 'DELETE' ? undefined : JSON.stringify({
          name: name ?? group?.name, avoid: group?.avoid ?? false,
        }),
      });
      if (!response.ok) throw new Error();
      notifyGroupsChanged();
      return true;
    } catch {
      setGroupError('Could not save scan group.');
      return false;
    }
  }

  return { groups, groupError, changeGroup };
}
