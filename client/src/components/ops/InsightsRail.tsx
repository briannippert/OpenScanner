/** Ops layout, right rail: today's numbers, hourly activity, busiest channels, radios and host health. */
import { memo } from 'react';
import { Box, Typography } from '@mui/material';
import type { SdrDeviceState } from '../../types';
import type { TransmissionStats } from '../../lib/stats';
import { formatCount, formatDuration } from '../../lib/stats';
import type { ActivityBucket } from '../../lib/activityGrid';
import { text } from '../../theme/tokens';
import { channelColor, type SystemStats } from './opsData';
import { ActivityBars, HealthBlock, Kpi, Label, Panel, RankBars } from './OpsParts';

interface Props {
  stats: TransmissionStats | null;
  activity: ActivityBucket[];
  sys: SystemStats | null;
  devices?: SdrDeviceState[];
}

function InsightsRail({ stats, activity, sys, devices }: Props) {
  const s = stats?.summary;
  const thisHour = activity.at(-1)?.count;
  const busiest = (stats?.channels ?? []).slice(0, 5);

  return (
    <>
      <Panel>
        <Label right={<Typography sx={{ fontSize: '0.6875rem', color: text.disabled }}>last 24h</Typography>}>Activity</Label>
        <Box sx={{ display: 'grid', gridTemplateColumns: '1fr 1fr', gap: 0.75, mb: activity.length ? 1.25 : 0 }}>
          <Kpi label="Calls" value={s ? formatCount(s.transmissions) : '—'} sub={thisHour != null ? `${thisHour} this hour` : undefined} />
          <Kpi label="Airtime" value={s ? formatDuration(s.airtimeSeconds) : '—'} sub={s ? `longest ${formatDuration(s.longestSeconds)}` : undefined} />
          <Kpi label="Tone-outs" value={s ? String(s.toneOuts) : '—'}
            sub={stats?.tones.length ? stats.tones.slice(0, 2).map(t => `${t.name} ×${t.count}`).join(' · ') : undefined} />
          <Kpi label="Transcribed" value={s?.transmissions ? `${Math.round((s.transcribed / s.transmissions) * 100)}%` : '—'}
            sub={sys ? `${sys.transcription.queued} queued` : undefined} />
        </Box>
        {activity.length > 0 && <ActivityBars buckets={activity} />}
      </Panel>

      {busiest.length > 0 && (
        <Panel>
          <Label>Busiest channels</Label>
          <RankBars rows={busiest.map(c => ({ key: `${c.alphaTag}|${c.frequency}`, label: c.alphaTag || `${c.frequency} MHz`, value: c.count, color: channelColor(c.alphaTag) }))} />
        </Panel>
      )}

      {(devices?.length || sys) && (
        <Panel>
          <Label>Radios &amp; system</Label>
          <HealthBlock devices={devices} sys={sys} />
        </Panel>
      )}
    </>
  );
}

export default memo(InsightsRail);
