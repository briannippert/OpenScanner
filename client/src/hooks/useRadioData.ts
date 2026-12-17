import { useEffect, useState } from 'react';
import { apiJson } from '../components/common/apiBase';
import type { NameFor } from '../lib/aliasLabels';

export type Protocol = 'P25' | 'DMR';

export interface Report {
  protocol: Protocol;
  colorCode: number | null;
  slot: number | null;
  id: number;
  received: string;
  frequency: number;
  alphaTag: string;
  nac: string;
  kind: string;
  detail: string;
  unitId: number | null;
  direction: 'SRC' | 'DST' | null;
  lat: number | null;
  lon: number | null;
}

export function unitName(r: Report, nameFor?: NameFor) {
  if (!r.unitId) return 'Unidentified';
  const alias = nameFor?.('SRC', r.unitId, r.alphaTag, r.frequency);
  return alias ? `${alias} (${r.unitId})` : String(r.unitId);
}

export function latestPositions(rows: Report[]) {
  const seen = new Set<string>();
  return rows.filter(r => {
    if (r.kind !== 'GPS' || r.lat == null || r.lon == null) return false;
    const key = `${r.protocol}/${r.frequency}/${r.protocol === 'DMR' ? r.colorCode : r.nac}/${r.unitId ?? [r.lat, r.lon].join(',')}`;
    if (seen.has(key)) return false;
    seen.add(key);
    return true;
  });
}

const NO_ROWS: Report[] = [];

const sameRows = (a: Report[], b: Report[]) =>
  a.length === b.length && a.every((row, i) => JSON.stringify(row) === JSON.stringify(b[i]));

export function useRadioData(protocol: Protocol, enabled = true, gpsOnly = false) {
  // Rows are kept with the protocol they belong to, so another protocol's rows are never
  // shown while the new ones load.
  const [data, setData] = useState<{ protocol: Protocol; rows: Report[] }>({ protocol, rows: [] });
  const [error, setError] = useState(false);
  useEffect(() => {
    if (!enabled) return;
    const controller = new AbortController();
    let timer: ReturnType<typeof setTimeout>;
    const poll = async () => {
      const result = await apiJson<Report[]>((protocol === 'DMR' ? '/api/dmr-data' : '/api/p25-data') + (gpsOnly ? '?gpsOnly=true' : ''), { signal: controller.signal });
      if (controller.signal.aborted) return;
      setError(!Array.isArray(result));
      // Kept only when nothing changed, so an unchanged poll doesn't redraw the map. Comparing
      // just the length and first id missed a row updated in place (its GPS fix filled in).
      if (Array.isArray(result)) setData(previous =>
        previous.protocol === protocol && sameRows(previous.rows, result) ? previous : { protocol, rows: result });
      timer = setTimeout(poll, 5000);
    };
    void poll();
    return () => { controller.abort(); clearTimeout(timer); };
  }, [protocol, enabled, gpsOnly]);
  return { rows: data.protocol === protocol ? data.rows : NO_ROWS, error };
}
