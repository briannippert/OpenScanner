import { useMemo, useState } from 'react';
import { Alert, Box, Chip, MenuItem, Stack, TextField, Typography } from '@mui/material';
import CallMap from '../components/map/CallMap';
import { latestPositions, unitName, useRadioData, type Protocol } from '../hooks/useRadioData';
import type { NameFor } from '../lib/aliasLabels';

const fresh = new Map<string, number>();

export default function RadioDataPage({ nameFor, protocol }: { nameFor: NameFor; protocol: Protocol }) {
  const { rows, error } = useRadioData(protocol);
  const dmr = protocol === 'DMR';
  const [channel, setChannel] = useState('');
  const [kind, setKind] = useState('All');
  const channels = new Map(rows.map(r => [String(r.frequency), r.alphaTag]));
  const scoped = useMemo(() => rows.filter(r => !channel || String(r.frequency) === channel), [rows, channel]);
  const positions = useMemo(() => latestPositions(scoped), [scoped]);
  const counts = new Map<string, number>();
  for (const row of scoped) counts.set(row.kind, (counts.get(row.kind) ?? 0) + 1);
  const visible = scoped.filter(r => kind === 'All' || (kind === 'Reports'
    ? !['Error', 'Preamble', 'Response'].includes(r.kind) : r.kind === kind));
  return (
    <Box sx={{ flex: 1, minWidth: 0, overflow: 'auto', p: { xs: 1.5, md: 3 } }}>
      <Stack direction="row" alignItems="center" gap={2} flexWrap="wrap" mb={1.5}>
        <Typography variant="h5" fontWeight={700} sx={{ flexGrow: 1 }}>{protocol} Data</Typography>
        <TextField select size="small" label="Channel" value={channel} sx={{ minWidth: 168 }}
          slotProps={{ select: { displayEmpty: true }, inputLabel: { shrink: true } }}
          onChange={e => setChannel(e.target.value)}>
          <MenuItem value="">All channels</MenuItem>
          {channel && !channels.has(channel) && <MenuItem value={channel}>{channel} MHz</MenuItem>}
          {[...channels].map(([freq, name]) => <MenuItem key={freq} value={freq}>{name} · {freq}</MenuItem>)}
        </TextField>
        <TextField select size="small" label="Event type" value={kind} sx={{ minWidth: 145 }} onChange={e => setKind(e.target.value)}>
          {['Reports', 'All', 'GPS', 'Text', 'Registration', 'Data', 'Response', ...(dmr ? [] : ['Preamble']), 'Error'].map(k =>
            <MenuItem key={k} value={k}>{k}</MenuItem>)}
        </TextField>
      </Stack>
      {error && <Alert severity="warning">Data refresh failed. Retrying…</Alert>}
      <Stack direction="row" alignItems="center" gap={1} flexWrap="wrap" mb={2}>
        <Typography variant="body2" color="text.secondary">{scoped.length} of the latest {rows.length} events</Typography>
        {[...counts].map(([k, n]) => <Chip size="small" key={k} label={k + ' · ' + n} onClick={() => setKind(k)} />)}
      </Stack>
      {positions.length > 0 && <>
        <Box sx={{ height: '34vh', minHeight: 210, position: 'relative', borderRadius: 2, overflow: 'hidden' }}>
          <CallMap calls={[]} layers="markers" selectedId={null} fresh={fresh} fitKey={0}
            onSelect={() => {}} onPlay={() => {}} positions={positions} nameFor={nameFor} key={channel} />
        </Box>
        <Typography variant="caption" color="text.secondary">Latest reported positions per channel. {dmr ? 'Fix age is unknown.' : 'Amber indicates a last fix of unknown age.'} Times show reception.</Typography>
      </>}
      <Typography variant="body2" color="text.secondary" my={1.5}>
        {kind === 'Reports' ? 'Reports hide acknowledgements, preambles and errors. Choose All for diagnostic traffic.' : 'Event times are local.'}
      </Typography>
      {!rows.length && !error && <Typography>Waiting for decoded reports. Voice calls and idle signals alone don’t create data events.</Typography>}
      {rows.length > 0 && !visible.length && <Typography>No matching reports. Choose All to include diagnostic events.</Typography>}
      {visible.map(r => <Box key={r.id} sx={{ py: 1.25, borderTop: 1, borderColor: 'divider', display: 'grid',
        gridTemplateColumns: { xs: '1fr', md: '170px 200px 130px 1fr' }, gap: 0.75, alignItems: 'center' }}>
        <Typography variant="body2" color="text.secondary">{new Date(r.received).toLocaleString()}</Typography>
        <Box><Typography fontWeight={600} variant="body2">{r.alphaTag}</Typography>
          <Typography variant="caption" color="text.secondary">{r.frequency} MHz · {dmr ? `CC ${r.colorCode ?? '?'} · TS ${r.slot}` : `NAC ${r.nac}`}</Typography></Box>
        <Typography variant="body2" color={r.kind === 'Error' ? 'warning.main' : 'primary.main'}>{r.kind}</Typography>
        <Typography variant="body2" sx={{ overflowWrap: 'anywhere' }}>
          {r.unitId && <b>{r.direction === 'DST' ? 'To' : 'From'} {unitName(r, nameFor)} · </b>}
          {r.detail}{r.lat != null && r.lon != null && ` · ${r.lat.toFixed(5)}, ${r.lon.toFixed(5)}`}
        </Typography>
      </Box>)}
    </Box>
  );
}
