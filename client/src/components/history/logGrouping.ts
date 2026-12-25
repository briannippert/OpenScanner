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

interface SingleLogEntry {
  kind: 'single';
  log: CallLog;
}

export type LogFeedEntry = IncidentGroup | SingleLogEntry;

/** The incident's units, each with its latest status when the server follows them: "Rescue 2 · at hospital". */
export const incidentUnits = (summary?: IncidentSummary | null): string[] =>
  summary?.unitStatuses?.length
    ? summary.unitStatuses.map(u => `${u.unit} · ${u.status.replace(/_/g, ' ')}`)
    : summary?.units ?? [];

/**
 * Groups transmissions that share an AI `incidentId` (with 2+ calls) into unified
 * incident cards positioned at the newest call's slot. Single-call entries and
 * non-incident chatter remain individual rows in chronological order.
 *
 * A call that another call's incident is named after belongs to that incident too. When a
 * follow-up links to a call that had no incident of its own (a dispatch with no location),
 * the server starts the incident with that call's id, but the page still has the call as it
 * was first sent, with no incidentId.
 */
export function groupCallLogs(
  logs: CallLog[],
  summaries?: ReadonlyMap<string, IncidentSummary>,
): LogFeedEntry[] {
  const named = new Set(logs.map(l => l.insight?.incidentId).filter((id): id is string => !!id));
  const incidentOf = (log: CallLog) =>
    log.insight?.incidentId || (log.insight?.isIncident && named.has(log.id) ? log.id : undefined);

  const byIncident = new Map<string, CallLog[]>();
  for (const log of logs) {
    const id = incidentOf(log);
    if (!id) continue;
    const bucket = byIncident.get(id);
    if (bucket) bucket.push(log);
    else byIncident.set(id, [log]);
  }

  const emitted = new Set<string>();
  const result: LogFeedEntry[] = [];

  for (const log of logs) {
    const incId = incidentOf(log);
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
      units: incidentUnits(summary),
      hasEmergency: bucket.some(c => c.detectedTone === 'EMRG'),
      toneOut,
    });
  }

  return result;
}
