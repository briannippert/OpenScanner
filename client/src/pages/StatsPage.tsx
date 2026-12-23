import React, { useEffect, useMemo, useState } from 'react';
import { Box, Typography, Alert } from '@mui/material';
import InsightsIcon from '@mui/icons-material/Insights';
import SectionCard from '../components/common/SectionCard';
import SegmentedControl from '../components/common/SegmentedControl';
import EmptyState from '../components/common/EmptyState';
import ActivityHeatmap from '../components/history/ActivityHeatmap';
import { apiJson } from '../components/common/apiBase';
import StatTile from '../components/stats/StatTile';
import ColumnChart, { type Column } from '../components/stats/ColumnChart';
import RankedBars, { type RankedRow } from '../components/stats/RankedBars';
import ChartCard from '../components/stats/ChartCard';
import ChartTable from '../components/stats/ChartTable';
import RangePicker from '../components/stats/RangePicker';
import { Legend } from '../components/stats/chartParts';
import { plural } from '../components/stats/chartFormat';
import { accent, text } from '../theme/tokens';
import type { NameFor } from '../lib/aliasLabels';
import type { CallScope } from '../lib/callScope';
import { callTypeLabel } from '../lib/callTypes';
import { PRESETS, customWindow, dayKey, type RangeKey } from '../lib/statsRange';
import {
  binHours, durationBucketLabel, formatCount, formatDuration, isHourly, makeSlots, percentChange,
  type StatsSummary, type TransmissionStats,
} from '../lib/stats';

interface Props {
  /** Resolves per-channel display names for talkgroups and source radios. */
  nameFor?: NameFor;
  /** Opens the call list on a channel, talkgroup or radio in the selected range. */
  onOpenCalls?: (scope: CallScope) => void;
}

type Metric = 'count' | 'airtime';
type IdRow = TransmissionStats['talkgroups'][number];

/** Categorical slots for the channels chart, validated in this order on the dark surface; then "Other". */
const CHANNEL_COLORS = ['#338ced', '#e76624', '#00a888', '#d28e05', '#e24d8b'];
const OTHER_COLOR = '#5b6678';

const channelName = (alphaTag: string, frequency: number) => alphaTag || `${frequency} MHz`;
const channelKey = (alphaTag: string, frequency: number) => `${alphaTag}|${frequency}`;
const idKey = (r: IdRow) => `${r.alphaTag}|${r.frequency}|${r.id}`;
const capitalize = (s: string) => s.charAt(0).toUpperCase() + s.slice(1);

const lastHeard = (iso?: string | null) => {
  const t = iso ? Date.parse(iso) : NaN;
  if (isNaN(t)) return undefined;
  const d = new Date(t);
  const day = d.toDateString() === new Date().toDateString() ? '' : `${d.toLocaleDateString([], { month: 'short', day: 'numeric' })} `;
  return `Last heard ${day}${d.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })}`;
};

const StatsPage: React.FC<Props> = ({ nameFor, onOpenCalls }) => {
  useEffect(() => { document.title = 'Statistics · OpenScanner'; }, []);
  const [range, setRange] = useState<RangeKey>('7');
  const [start, setStart] = useState(() => dayKey(new Date(Date.now() - 6 * 86_400_000)));
  const [end, setEnd] = useState(() => dayKey(new Date()));
  const [metric, setMetric] = useState<Metric>('count');
  const [loaded, setLoaded] = useState<{ key: string; stats: TransmissionStats } | null>(null);
  const [failed, setFailed] = useState(false);

  const custom = range === 'custom' ? customWindow(start, end) : null;
  const customError = custom && 'error' in custom ? custom.error : undefined;
  const query = range !== 'custom'
    ? `days=${range}`
    : custom && 'from' in custom ? `from=${encodeURIComponent(custom.from.toISOString())}&to=${encodeURIComponent(custom.to.toISOString())}` : null;

  // Load on mount and whenever the range changes. Previous figures stay on screen
  // while the new ones load, so switching ranges does not flash empty.
  useEffect(() => {
    if (!query) return;
    let cancelled = false;
    void apiJson<TransmissionStats>(`/api/history/stats?${query}&detail=true`).then(s => {
      if (cancelled) return;
      setFailed(s === null);
      if (s) setLoaded({ key: query, stats: s });
    });
    return () => { cancelled = true; };
  }, [query]);

  // Only show figures that belong to the selected range.
  const current = loaded && loaded.key === query ? loaded.stats : null;
  const view = useMemo(() => (current ? buildView(current) : null), [current]);
  const preset = PRESETS.find(p => p.value === range);
  const phrase = preset?.phrase ?? `${start} to ${end}`;
  const before = preset?.before ?? (view ? `the ${plural(view.spanDays, 'day')} before` : 'the period before');

  const scopeFor = (label: string, part: Omit<CallScope, 'label' | 'since' | 'until'>): CallScope =>
    ({ label: `${label} · ${phrase}`, since: view?.from.toISOString(), until: view?.to.toISOString(), ...part });

  const idRows = (rows: IdRow[], kind: 'TG' | 'SRC'): RankedRow[] => rows.map(r => ({
    key: idKey(r),
    name: nameFor?.(kind, r.id, r.alphaTag, r.frequency) ?? String(r.id),
    sub: channelName(r.alphaTag, r.frequency),
    count: r.count,
    detail: formatDuration(r.airtimeSeconds),
  }));
  const openId = (rows: IdRow[], kind: 'TG' | 'SRC') => onOpenCalls && ((row: RankedRow) => {
    const r = rows.find(x => idKey(x) === row.key);
    if (!r) return;
    onOpenCalls(scopeFor(`${kind === 'TG' ? 'Talkgroup' : 'Radio'} ${row.name} on ${row.sub}`, {
      channel: r.alphaTag || undefined, frequency: r.frequency, ...(kind === 'TG' ? { talkgroup: r.id } : { source: r.id }),
    }));
  });

  const sum = current?.summary;
  const prev = current?.previous ?? null;
  /** The change against the previous window, for a tile. */
  const change = (pick: (s: StatsSummary) => number, fmt: (n: number) => string = formatCount) => ({
    change: sum ? percentChange(pick(sum), prev && pick(prev)) : null,
    previousValue: prev ? fmt(pick(prev)) : undefined,
    previousLabel: before,
  });

  return (
    <Box sx={{ flexGrow: 1, minHeight: 0, overflowY: 'auto', p: { xs: 2, sm: 3 } }}>
      <Box sx={{ maxWidth: 1200, mx: 'auto', display: 'flex', flexDirection: 'column', gap: 2 }}>
        <Box sx={{ display: 'flex', alignItems: 'center', gap: 1.5 }}>
          <InsightsIcon color="primary" />
          <Typography variant="h5" component="h1">Statistics</Typography>
        </Box>
        {/* Filters: one row, above everything they scope. */}
        <RangePicker value={range} onChange={setRange} start={start} end={end} onStartChange={setStart} onEndChange={setEnd} error={customError} />

        {failed && <Alert severity="error">Could not load statistics from the server.</Alert>}

        {!current || !view || !sum ? (
          !failed && !customError && <Typography variant="body2" color="text.secondary" sx={{ py: 6, textAlign: 'center' }}>Loading…</Typography>
        ) : sum.transmissions === 0 ? (
          <EmptyState icon={<InsightsIcon />} title="Nothing recorded yet" hint={`No transmissions in ${phrase}.`} />
        ) : (
          <>
            <Box sx={{ display: 'grid', gap: 1.5, gridTemplateColumns: { xs: 'repeat(2, 1fr)', sm: 'repeat(4, 1fr)' } }}>
              <StatTile label="Transmissions" value={formatCount(sum.transmissions)} {...change(s => s.transmissions)}
                detail={view.hourly ? `${formatCount(sum.transmissions / Math.max(1, view.spanHours))} per hour` : `${formatCount(sum.transmissions / view.spanDays)} per day`} />
              <StatTile label="Airtime" value={formatDuration(sum.airtimeSeconds)} {...change(s => s.airtimeSeconds, formatDuration)}
                detail={`${((sum.airtimeSeconds / (view.spanHours * 3600)) * 100).toFixed(1)}% of the time`} />
              <StatTile label="Average length" value={formatDuration(sum.airtimeSeconds / sum.transmissions)}
                {...change(s => (s.transmissions ? s.airtimeSeconds / s.transmissions : 0), formatDuration)}
                detail={`longest ${formatDuration(sum.longestSeconds)}`} />
              <StatTile label="Active channels" value={formatCount(sum.activeChannels)} {...change(s => s.activeChannels)}
                detail={sum.activeTalkgroups || sum.activeRadios ? `${plural(sum.activeTalkgroups ?? 0, 'talkgroup')} · ${plural(sum.activeRadios ?? 0, 'radio')}` : undefined} />
              <StatTile label="Transcribed" value={`${Math.round((sum.transcribed / sum.transmissions) * 100)}%`}
                detail={`${formatCount(sum.transcribed)} of ${formatCount(sum.transmissions)}`} />
              <StatTile label="Fire tone-outs" value={formatCount(sum.toneOuts)} {...change(s => s.toneOuts)} />
              <StatTile label="Emergencies" value={formatCount(sum.emergencies ?? 0)} {...change(s => s.emergencies ?? 0)} />
              <StatTile label="Incidents" value={formatCount(sum.incidents ?? 0)} {...change(s => s.incidents ?? 0)}
                detail={sum.incidents ? undefined : 'from AI analysis'} />
            </Box>

            <ChartCard
              title={`${metric === 'count' ? 'Transmissions' : 'Airtime'} per ${view.hourly ? 'hour' : 'day'}`}
              controls={
                <SegmentedControl<Metric>
                  aria-label="Measure" size="small" value={metric} onChange={setMetric}
                  segments={[{ value: 'count', label: 'Count' }, { value: 'airtime', label: 'Airtime' }]}
                />
              }
              table={
                <ChartTable
                  caption={`Transmissions and airtime per ${view.hourly ? 'hour' : 'day'}`}
                  columns={[view.hourly ? 'Hour' : 'Day', 'Transmissions', 'Airtime', `Transmissions, ${before}`]}
                  rows={view.slots.map((s, i) => [view.slotLabel(s), view.counts[i], formatDuration(view.airtime[i]), view.prevCounts[i]])}
                />
              }
            >
              {prev && (
                <Box sx={{ mb: 1.5 }}>
                  <Legend items={[
                    { key: 'now', name: capitalize(phrase.replace(/^the /, '')), color: accent.main },
                    { key: 'before', name: capitalize(before), color: text.secondary, dashed: true },
                  ]} />
                </Box>
              )}
              <ColumnChart
                columns={view.slots.map((s, i): Column => {
                  const value = metric === 'count' ? view.counts[i] : view.airtime[i];
                  const previous = prev ? (metric === 'count' ? view.prevCounts[i] : view.prevAirtime[i]) : undefined;
                  const fmt = (v: number) => (metric === 'count' ? plural(v, 'transmission') : formatDuration(v));
                  return {
                    key: String(s.getTime()), value, previous, tick: view.tickLabel(s),
                    tooltip: `${view.slotLabel(s)}: ${fmt(value)}${previous !== undefined ? ` (${fmt(previous)} in ${before})` : ''}`,
                  };
                })}
                format={metric === 'count' ? formatCount : formatDuration}
                ariaLabel={`${metric === 'count' ? 'Transmissions' : 'Airtime'} per ${view.hourly ? 'hour' : 'day'} over ${phrase}.`}
              />
            </ChartCard>

            {view.channelColumns && (
              <ChartCard
                title={`Busiest channels per ${view.hourly ? 'hour' : 'day'}`}
                table={
                  <ChartTable
                    caption="Transmissions per channel"
                    columns={[view.hourly ? 'Hour' : 'Day', ...view.channelLegend.map(l => l.name)]}
                    rows={view.slots.map((s, i) => [view.slotLabel(s), ...(view.channelColumns![i].segments ?? []).map(x => x.value)])}
                  />
                }
              >
                <Box sx={{ mb: 1.5 }}><Legend items={view.channelLegend} /></Box>
                <ColumnChart
                  columns={view.channelColumns} format={formatCount} labelPeak={false}
                  ariaLabel={`Transmissions per ${view.hourly ? 'hour' : 'day'} for the ${view.channelLegend.length - 1} busiest channels and all others.`}
                />
              </ChartCard>
            )}

            <Box sx={{ display: 'grid', gap: 2, gridTemplateColumns: { xs: '1fr', md: '1fr 1fr' }, alignItems: 'start' }}>
              <SectionCard title="Busiest channels">
                <RankedBars
                  empty="No channel activity."
                  onSelect={onOpenCalls && (row => {
                    const c = current.channels.find(x => channelKey(x.alphaTag, x.frequency) === row.key);
                    if (c) onOpenCalls(scopeFor(row.name, { channel: c.alphaTag || undefined, frequency: c.frequency }));
                  })}
                  rows={current.channels.map(c => {
                    const key = channelKey(c.alphaTag, c.frequency);
                    return {
                      key,
                      name: channelName(c.alphaTag, c.frequency),
                      sub: c.alphaTag ? `${c.frequency} MHz` : undefined,
                      count: c.count,
                      detail: formatDuration(c.airtimeSeconds),
                      note: lastHeard(c.lastHeard),
                      trend: view.channelTrends.get(key),
                      color: view.channelColorOf.get(key),
                    };
                  })}
                />
              </SectionCard>
              {view.durations.length > 0 && (
                <ChartCard
                  title="Transmission length"
                  table={
                    <ChartTable caption="Transmissions by length" columns={['Length', 'Transmissions']}
                      rows={view.durations.map(d => [durationBucketLabel(d.minSeconds, d.maxSeconds), d.count])} />
                  }
                >
                  <ColumnChart
                    everyTick height={140} format={formatCount}
                    columns={view.durations.map(d => {
                      const label = durationBucketLabel(d.minSeconds, d.maxSeconds);
                      return {
                        key: String(d.minSeconds), value: d.count, tick: label,
                        tooltip: `${label}: ${plural(d.count, 'transmission')} (${Math.round((d.count / sum.transmissions) * 100)}%)`,
                      };
                    })}
                    ariaLabel="How many transmissions fall in each length range."
                  />
                </ChartCard>
              )}
              <SectionCard title="Busiest talkgroups">
                <RankedBars empty="No talkgroup IDs were received." rows={idRows(current.talkgroups, 'TG')} onSelect={openId(current.talkgroups, 'TG')} />
              </SectionCard>
              <SectionCard title="Most active radios">
                <RankedBars empty="No radio IDs were received." rows={idRows(current.sources, 'SRC')} onSelect={openId(current.sources, 'SRC')} />
              </SectionCard>
              <SectionCard title="Fire tone-outs">
                <RankedBars
                  empty={`No tone-outs in ${phrase}.`} unit="tone-out"
                  rows={current.tones.map(t => ({ key: t.name, name: t.name, count: t.count }))}
                />
              </SectionCard>
              {(current.callTypes?.length ?? 0) > 0 && (
                <SectionCard title="Incident types">
                  <RankedBars empty="" unit="incident"
                    rows={current.callTypes!.map(t => ({ key: t.name, name: callTypeLabel(t.name), count: t.count }))} />
                </SectionCard>
              )}
              {(current.services?.length ?? 0) > 0 && (
                <SectionCard title="Calls by service">
                  <RankedBars empty=""
                    rows={current.services!.map(t => ({ key: t.name, name: t.name.length <= 3 ? t.name.toUpperCase() : capitalize(t.name), count: t.count }))} />
                </SectionCard>
              )}
            </Box>
          </>
        )}

        {/* Always four weeks, whatever the range above: a weekday-by-hour pattern
            needs several of each weekday to mean anything. */}
        <SectionCard title="Weekly pattern · last 4 weeks">
          <ActivityHeatmap />
        </SectionCard>
      </Box>
    </Box>
  );
};

/** Everything the charts need from one response, worked out once per response. */
function buildView(s: TransmissionStats) {
  const to = s.to ? new Date(s.to) : new Date();
  const from = s.from ? new Date(s.from) : new Date(to.getTime() - s.days * 86_400_000);
  const spanMs = to.getTime() - from.getTime();
  const hourly = isHourly(from, to);
  const slots = makeSlots(from, to);
  const series = s.series ?? [];
  const previous = s.previousSeries ?? [];

  const slotLabel = (d: Date) => hourly
    ? `${d.toLocaleDateString([], { weekday: 'short' })} ${String(d.getHours()).padStart(2, '0')}:00`
    : d.toLocaleDateString([], { weekday: 'short', month: 'short', day: 'numeric' });
  const tickLabel = (d: Date) => hourly
    ? String(d.getHours()).padStart(2, '0')
    : d.toLocaleDateString([], { month: 'short', day: 'numeric' });

  const counts = binHours(slots, series, b => b.count);

  // Each channel's activity per slot, for its sparkline and the stacked chart.
  const channelTrends = new Map<string, number[]>();
  for (const c of s.channels) {
    const key = channelKey(c.alphaTag, c.frequency);
    const hours = (s.channelSeries ?? []).filter(h => channelKey(h.alphaTag, h.frequency) === key);
    if (hours.length > 0) channelTrends.set(key, binHours(slots, hours, h => h.count));
  }

  // The busiest channels, each with its own color in rank order; the rest fold into "Other".
  const stacked = s.channels.slice(0, CHANNEL_COLORS.length).filter(c => channelTrends.has(channelKey(c.alphaTag, c.frequency)));
  const channelColorOf = new Map(stacked.map((c, i) => [channelKey(c.alphaTag, c.frequency), CHANNEL_COLORS[i]]));
  const channelLegend = [
    ...stacked.map(c => {
      const key = channelKey(c.alphaTag, c.frequency);
      return { key, name: channelName(c.alphaTag, c.frequency), color: channelColorOf.get(key)! };
    }),
    { key: 'other', name: 'Other channels', color: OTHER_COLOR },
  ];
  const nameOf = new Map(channelLegend.map(l => [l.key, l.name]));
  // One channel stacked on "Other" says nothing the chart above does not.
  const channelColumns: Column[] | null = stacked.length < 2 ? null : slots.map((slot, i) => {
    const parts = stacked.map(c => {
      const key = channelKey(c.alphaTag, c.frequency);
      return { key, value: channelTrends.get(key)![i], color: channelColorOf.get(key)! };
    });
    const other = Math.max(0, counts[i] - parts.reduce((n, p) => n + p.value, 0));
    const segments = [...parts, { key: 'other', value: other, color: OTHER_COLOR }];
    return {
      key: String(slot.getTime()), value: counts[i], segments, tick: tickLabel(slot),
      tooltip: (
        <Box>
          <Box sx={{ fontWeight: 600, mb: 0.25 }}>{slotLabel(slot)}: {plural(counts[i], 'transmission')}</Box>
          {segments.filter(x => x.value > 0).map(x => <Box key={x.key}>{nameOf.get(x.key)}: {x.value.toLocaleString('en-US')}</Box>)}
        </Box>
      ),
    };
  });

  return {
    from, to, hourly, slots, slotLabel, tickLabel,
    spanHours: spanMs / 3_600_000,
    spanDays: Math.max(1, Math.round(spanMs / 86_400_000)),
    counts,
    airtime: binHours(slots, series, b => b.airtimeSeconds),
    prevCounts: binHours(slots, previous, b => b.count, spanMs),
    prevAirtime: binHours(slots, previous, b => b.airtimeSeconds, spanMs),
    channelColorOf: channelColumns ? channelColorOf : new Map<string, string>(),
    channelTrends, channelLegend, channelColumns,
    durations: s.durations ?? [],
  };
}

export default StatsPage;
