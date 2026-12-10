import type { CallLog, IncidentSummary } from '../../types';
import { callTypeLabel } from '../../lib/callTypes';

export interface IncidentGroup {
  kind: 'incident';
  key: string;
  calls: CallLog[];
  summary?: IncidentSummary;
  callType?: string | null;
  headline: string;
  address?: string | null;
  status?: string | null;
  units: string[];
  hasEmergency: boolean;
  toneOut?: string;
}

export interface SingleLogEntry {
  kind: 'single';
  log: CallLog;
}

export type LogFeedEntry = IncidentGroup | SingleLogEntry;

/**
 * Groups transmissions that share an AI `incidentId` (with 2+ calls) into unified
 * incident cards positioned at the newest call's slot. Single-call entries and
 * non-incident chatter remain individual rows in chronological order.
 */
export function groupCallLogs(
  logs: CallLog[],
  summaries?: ReadonlyMap<string, IncidentSummary>,
): LogFeedEntry[] {
  const byIncident = new Map<string, CallLog[]>();
  for (const log of logs) {
    const id = log.insight?.incidentId;
    if (!id) continue;
    const bucket = byIncident.get(id);
    if (bucket) bucket.push(log);
    else byIncident.set(id, [log]);
  }

  const emitted = new Set<string>();
  const result: LogFeedEntry[] = [];

  for (const log of logs) {
    const incId = log.insight?.incidentId;
    const bucket = incId ? byIncident.get(incId) : undefined;

    if (!incId || !bucket || bucket.length < 2) {
      result.push({ kind: 'single', log });
      continue;
    }
    if (emitted.has(incId)) continue;
    emitted.add(incId);

    const latest = bucket[0];
    const summary = summaries?.get(incId);
    const callType = summary?.callType || latest.insight?.callType;
    const address = latest.insight?.matchedAddress || latest.insight?.address || latest.insight?.placeName;
    const fallbackHeadline = [latest.insight?.summary, address].filter(Boolean).join(' · ')
      || callTypeLabel(callType);
    const toneOut = bucket.find(c => c.detectedTone && c.detectedTone !== 'EMRG')?.detectedTone;

    result.push({
      kind: 'incident',
      key: incId,
      calls: bucket,
      summary,
      callType,
      headline: summary?.headline || fallbackHeadline,
      address,
      status: summary?.status || latest.insight?.incidentStatus,
      units: summary?.units ?? [],
      hasEmergency: bucket.some(c => c.detectedTone === 'EMRG'),
      toneOut,
    });
  }

  return result;
}
