import { describe, it, expect } from 'vitest';
import type { CallLog, IncidentSummary } from '../../types';
import { groupCallLogs, incidentUnits } from './logGrouping';

const makeLog = (id: string, timestamp: string, incidentId?: string, extra?: Partial<CallLog>): CallLog => ({
  id,
  timestamp,
  frequency: 154.43,
  alphaTag: 'County Fire Disp',
  description: 'Fire dispatch',
  insight: incidentId
    ? {
        transmissionId: id,
        analyzedAt: timestamp,
        isIncident: true,
        callType: 'fire',
        service: 'fire',
        summary: 'Structure fire',
        address: '42 Orchard Ln',
        incidentId,
      }
    : undefined,
  ...extra,
});

describe('groupCallLogs', () => {
  it('groups calls sharing an incidentId (2+ calls) at the newest call position', () => {
    const logs = [
      makeLog('c3', '2026-12-08T09:32:00Z', 'inc-1', { alphaTag: 'Fireground 1' }),
      makeLog('c2', '2026-12-08T09:31:00Z'), // routine chatter
      makeLog('c1', '2026-12-08T09:30:00Z', 'inc-1', { detectedTone: 'Station 3' }),
    ];

    const entries = groupCallLogs(logs);
    expect(entries).toHaveLength(2);
    expect(entries[0].kind).toBe('incident');
    if (entries[0].kind === 'incident') {
      expect(entries[0].key).toBe('inc-1');
      expect(entries[0].calls.map(c => c.id)).toEqual(['c3', 'c1']);
      expect(entries[0].toneOut).toBe('Station 3');
      expect(entries[0].headline).toBe('Structure fire · 42 Orchard Ln');
    }
    expect(entries[1]).toEqual({ kind: 'single', log: logs[1] });
  });

  it('puts a call in the incident named after it, though the page has it without an incidentId', () => {
    const dispatch = makeLog('d1', '2026-12-08T09:30:00Z', undefined, {
      insight: { transmissionId: 'd1', analyzedAt: '2026-12-08T09:30:00Z', isIncident: true, callType: 'traffic_collision', incidentId: null },
    });
    const logs = [
      makeLog('f2', '2026-12-08T09:34:00Z', 'd1'),
      makeLog('f1', '2026-12-08T09:33:00Z', 'd1'),
      dispatch,
    ];
    const entries = groupCallLogs(logs);
    expect(entries).toHaveLength(1);
    expect(entries[0].kind === 'incident' && entries[0].calls.map(c => c.id)).toEqual(['f2', 'f1', 'd1']);
  });

  it('leaves chatter out of an incident named after it', () => {
    const chatter = makeLog('d1', '2026-12-08T09:30:00Z', undefined, {
      insight: { transmissionId: 'd1', analyzedAt: '2026-12-08T09:30:00Z', isIncident: false, incidentId: null },
    });
    const entries = groupCallLogs([makeLog('f2', '2026-12-08T09:34:00Z', 'd1'), makeLog('f1', '2026-12-08T09:33:00Z', 'd1'), chatter]);
    expect(entries.map(e => e.kind)).toEqual(['incident', 'single']);
  });

  it('keeps single-call incidents as individual rows', () => {
    const logs = [makeLog('c1', '2026-12-08T09:30:00Z', 'inc-solo')];
    const entries = groupCallLogs(logs);
    expect(entries).toHaveLength(1);
    expect(entries[0]).toEqual({ kind: 'single', log: logs[0] });
  });

  it('enriches grouped incidents with IncidentSummary headline, status, and units', () => {
    const logs = [
      makeLog('c2', '2026-12-08T09:32:00Z', 'inc-1'),
      makeLog('c1', '2026-12-08T09:30:00Z', 'inc-1', { detectedTone: 'EMRG' }),
    ];
    const summary: IncidentSummary = {
      incidentId: 'inc-1',
      headline: 'Working Structure Fire · 42 Orchard Ln',
      summary: 'Engine 31 established command, smoke showing.',
      callType: 'fire',
      status: 'On Scene',
      units: ['Engine 31', 'Medic 31'],
      timeline: [],
      omitted: 0,
      callCount: 2,
      updatedAt: '2026-12-08T09:32:10Z',
    };
    const entries = groupCallLogs(logs, new Map([['inc-1', summary]]));
    expect(entries).toHaveLength(1);
    if (entries[0].kind === 'incident') {
      expect(entries[0].headline).toBe('Working Structure Fire · 42 Orchard Ln');
      expect(entries[0].status).toBe('On Scene');
      expect(entries[0].units).toEqual(['Engine 31', 'Medic 31']);
      expect(entries[0].hasEmergency).toBe(true);
    }
  });

  it('shows where each unit is when the server follows them', () => {
    const summary = {
      incidentId: 'inc-1', units: ['Rescue 2'], timeline: [], omitted: 0, callCount: 2, updatedAt: '',
      unitStatuses: [{ unit: 'Rescue 2', status: 'at_hospital', since: '2026-12-08T09:50:00Z' }],
    };
    expect(incidentUnits(summary)).toEqual(['Rescue 2 · at hospital']);
    expect(incidentUnits({ ...summary, unitStatuses: [] })).toEqual(['Rescue 2']);
    expect(incidentUnits(undefined)).toEqual([]);
  });
});
