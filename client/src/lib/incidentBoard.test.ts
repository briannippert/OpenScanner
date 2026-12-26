import { describe, expect, it } from 'vitest';
import type { CallLog, Channel, IncidentCall, IncidentSummary, TransmissionInsight } from '../types';
import {
  boardReducer, buildIncidents, channelTowns, describeIncident, emptyBoard, incidentChannels, isOver, isUrgent, isVague, passesFilter,
  shortAge, shownStatus, splitAddress, townOf, type BoardAction,
} from './incidentBoard';

const NOW = Date.parse('2026-12-25T12:00:00Z');
const MIN = 60_000;
const at = (minutesAgo: number) => new Date(NOW - minutesAgo * MIN).toISOString();

const call = (id: string, minutesAgo: number, over: Partial<IncidentCall> = {}): IncidentCall => ({
  id, timestamp: at(minutesAgo), frequency: 155, alphaTag: 'Salem Fire', callType: 'medical', incidentId: 'i1', ...over,
});
const summary = (over: Partial<IncidentSummary> = {}): IncidentSummary => ({
  incidentId: 'i1', units: [], timeline: [], omitted: 0, callCount: 2, updatedAt: at(0), ...over,
});
const build = (calls: IncidentCall[], ...summaries: IncidentSummary[]) =>
  buildIncidents(calls, new Map(summaries.map(s => [s.incidentId, s])));
const log = (id: string, minutesAgo: number, insight?: Partial<TransmissionInsight>): CallLog => ({
  id, timestamp: at(minutesAgo), frequency: 155, alphaTag: 'Salem Fire', description: '',
  insight: insight && { transmissionId: id, analyzedAt: at(0), isIncident: true, callType: 'medical', incidentId: 'i1', ...insight },
});
const run = (...actions: BoardAction[]) => actions.reduce(boardReducer, emptyBoard(NOW));

describe('splitAddress', () => {
  it.each([
    ['55 BUTLER ST, SALEM, NH, 03079', '55 BUTLER ST', 'Salem'],
    ['1 MAIN ST, NORTH ANDOVER, MASSACHUSETTS', '1 MAIN ST', 'North Andover'],
    ['I 93, ROCKINGHAM COUNTY, NH', 'I 93, ROCKINGHAM COUNTY, NH', ''],
    ['55 Butler Street', '55 Butler Street', ''],
    ['Main and Elm, by the church', 'Main and Elm, by the church', ''],
  ])('%s', (address, street, town) => expect(splitAddress(address)).toEqual({ street, town }));
});

describe('incidentChannels', () => {
  it('lists each channel once, the latest heard first, by frequency if it has no name', () => {
    const [inc] = build([call('c', 1), call('b', 3, { alphaTag: undefined, frequency: 154.755 }), call('a', 5)]);
    expect(incidentChannels(inc)).toEqual(['Salem Fire', '154.7550 MHz']);
  });
});

describe('buildIncidents', () => {
  it('groups calls, oldest first, and prefers the summary', () => {
    const [inc, ...rest] = build(
      [call('b', 1, { summary: 'Unit clear', address: null }), call('a', 5, { address: '5 Elm St', service: 'fire' })],
      summary({ headline: 'Fall at 5 Elm St', status: 'on_scene', units: ['Rescue 2'] }),
    );
    expect(rest).toEqual([]);
    expect(inc.calls.map(c => c.id)).toEqual(['a', 'b']);
    expect(inc).toMatchObject({ headline: 'Fall at 5 Elm St', status: 'on_scene', units: ['Rescue 2'], location: '5 Elm St', service: 'fire', summary: 'Unit clear' });
  });

  it('takes the status of a call made since the summary', () => {
    const s = summary({ status: 'on_scene', updatedAt: at(3) });
    expect(build([call('b', 1, { incidentStatus: 'cleared' }), call('a', 5)], s)[0].status).toBe('cleared');
    expect(build([call('b', 4, { incidentStatus: 'cleared' }), call('a', 5)], s)[0].status).toBe('on_scene');
  });

  it('counts the first call in, whose incident is named after it but was never sent with the id', () => {
    expect(build([call('b', 1, { incidentId: 'a' }), call('a', 5, { incidentId: null })])).toHaveLength(1);
  });
});

it('clears an incident that has gone quiet, whatever was last heard', () => {
  const [inc] = build([call('a', 19, { incidentStatus: 'on_scene' })]);
  expect(isOver(inc, NOW)).toBe(false);
  expect(shownStatus(inc, NOW)).toBe('on_scene');
  expect(shownStatus(inc, NOW + MIN)).toBe('cleared');
});

it('filters by kind, cleared and vague, but never calls an alert vague', () => {
  const [vague] = build([call('a', 1, { callType: 'other' })]);
  expect(isVague(vague)).toBe(true);
  expect(isVague(vague, new Set(['a']))).toBe(false);
  expect(isUrgent(build([call('a', 1, { detectedTone: 'EMRG' })])[0])).toBe(true);
  expect(isVague(build([call('a', 1, { callType: 'other', address: '5 Elm St' })])[0])).toBe(false);

  const all = { group: 'all', hideCleared: false, hideVague: false } as const;
  expect(passesFilter(vague, all, NOW)).toBe(true);
  expect(passesFilter(vague, { ...all, hideVague: true }, NOW)).toBe(false);
  expect(passesFilter(vague, { ...all, group: 'fire' }, NOW)).toBe(false);
  expect(passesFilter(vague, { ...all, hideCleared: true }, NOW + 30 * MIN)).toBe(false);
});

it('guesses a town from the channel, except where its incidents are elsewhere or it lists several', () => {
  const channel = (alphaTag: string, city: string) => ({ alphaTag, city }) as Channel;
  const incidents = build([
    call('a', 1, { incidentId: 'a', alphaTag: 'Regional', matchedAddress: '1 MAIN ST, DERRY, NH' }),
    call('b', 2, { incidentId: 'b' }),
    call('c', 3, { incidentId: 'c', alphaTag: 'Regional' }),
  ]);
  const towns = channelTowns([channel('Salem Fire', 'Salem'), channel('Regional', 'Windham'), channel('Two', 'Salem/Pelham')], incidents);
  expect(incidents.map(i => townOf(i, towns))).toEqual([
    { town: 'Derry', guess: false }, { town: 'Salem', guess: true }, { town: '', guess: false },
  ]);
  expect(towns.has('Two')).toBe(false);
});

it('says more than the call type when it can', () => {
  const calls = [call('a', 1, { callType: 'traffic_stop', summary: 'Stop on Main St' })];
  expect(describeIncident(build(calls, summary({ headline: 'Traffic stop' }))[0])).toBe('Stop on Main St');
  expect(describeIncident(build(calls, summary({ headline: 'Stop, one in custody' }))[0])).toBe('Stop, one in custody');
});

it('shortens ages', () => expect([30_000, 5 * MIN, 150 * MIN].map(shortAge)).toEqual(['now', '5m', '2h']));

describe('boardReducer', () => {
  const loaded: BoardAction = { type: 'loaded', calls: [call('a', 5, { incidentStatus: 'dispatched' })], now: NOW };

  it('treats only what comes after the load as news, until it is opened', () => {
    let s = run(loaded);
    expect(s.unread.size).toBe(0);
    s = boardReducer(s, { type: 'log', log: log('b', 1, { incidentStatus: 'on_scene' }), now: NOW });
    expect([...s.unread]).toEqual(['i1']);
    expect(s.changed.get('i1')).toBe(NOW);
    s = boardReducer(s, { type: 'open', id: 'i1' });
    expect(s.unread.size + s.changed.size).toBe(0);
    expect(s.read.has('i1')).toBe(true);
    s = boardReducer(s, { type: 'log', log: log('c', 0, { incidentStatus: 'cleared' }), now: NOW });
    expect(s.unread.size).toBe(0); // it is open
  });

  it('is not news when another call leaves the status alone', () => {
    const s = run(loaded, { type: 'log', log: log('b', 1, {}), now: NOW });
    expect(s.incidents[0].calls).toHaveLength(2);
    expect(s.unread.size).toBe(0);
  });

  it('marks everything seen', () => {
    const s = run(loaded, { type: 'log', log: log('n', 0, { incidentId: 'n' }), now: NOW }, { type: 'seen' });
    expect(s.unread.size + s.changed.size).toBe(0);
    expect([...s.read].sort()).toEqual(['i1', 'n']);
  });

  it('ignores calls that are not incidents, and drops one analyzed again as chatter', () => {
    const s = run(loaded);
    expect(boardReducer(s, { type: 'log', log: log('x', 0), now: NOW })).toBe(s);
    expect(boardReducer(s, { type: 'log', log: log('a', 5), now: NOW })).toBe(s); // not analyzed again yet
    expect(boardReducer(s, { type: 'log', log: log('a', 5, { isIncident: false }), now: NOW }).incidents).toEqual([]);
  });

  it('keeps what arrived live over an answer that was already on its way', () => {
    const s = run(loaded, { type: 'loading' },
      { type: 'log', log: log('a', 5, { isIncident: false }), now: NOW },
      { type: 'log', log: log('n', 0, { incidentId: 'n' }), now: NOW }, loaded);
    expect(s.incidents.map(i => i.id)).toEqual(['n']);
  });

  it('keeps the newer summary, from the load or live', () => {
    const s = run(
      { type: 'loaded', calls: [call('a', 5, { incidentSummary: summary({ headline: 'Old', updatedAt: at(4) }) })], now: NOW },
      { type: 'summary', summary: summary({ headline: 'New', updatedAt: at(1) }), now: NOW },
      { type: 'summary', summary: summary({ headline: 'Older', updatedAt: at(9) }), now: NOW },
    );
    expect(s.incidents[0].headline).toBe('New');
  });

  it('forgets an incident a day after its last call, and closes it', () => {
    const s = run(loaded, { type: 'open', id: 'i1' }, { type: 'tick', now: NOW + 24 * 60 * MIN });
    expect(s.incidents).toEqual([]);
    expect(s.calls).toEqual([]);
    expect(s.openId).toBeNull();
  });
});
