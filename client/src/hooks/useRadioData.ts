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

export function useRadioData(protocol: Protocol, enabled = true, gpsOnly = false) {
  const [rows, setRows] = useState<Report[]>([]);
  const [error, setError] = useState(false);
  useEffect(() => {
    if (!enabled) return;
    const controller = new AbortController();
    let timer: ReturnType<typeof setTimeout>;
    const poll = async () => {
      const result = await apiJson<Report[]>((protocol === 'DMR' ? '/api/dmr-data' : '/api/p25-data') + (gpsOnly ? '?gpsOnly=true' : ''), { signal: controller.signal });
      if (controller.signal.aborted) return;
      setError(!Array.isArray(result));
      if (Array.isArray(result)) setRows(previous => previous.length === result.length && previous[0]?.id === result[0]?.id ? previous : result);
      timer = setTimeout(poll, 5000);
    };
    void poll();
    return () => { controller.abort(); clearTimeout(timer); };
  }, [protocol, enabled, gpsOnly]);
  return { rows, error };
}
