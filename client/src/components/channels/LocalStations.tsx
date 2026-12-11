import { useEffect, useMemo, useRef, useState } from 'react';
import { Accordion, AccordionDetails, AccordionSummary, Alert, Box, Button, CircularProgress, FormControlLabel, Switch, MenuItem, List, ListItem, ListItemText, TextField, Typography } from '@mui/material';
import ExpandMoreIcon from '@mui/icons-material/ExpandMore';
import { describeEmission } from '../../lib/emissionDesignators';
import type { Channel, RadiosResponse } from '../../types';

type Station = { callSign: string; licensee: string; city: string; state: string; frequency: number; latitude: number; longitude: number; emissions: string[]; mode: string | null };
export default function LocalStations({ onSelect, onConfigured, hasSdr = true, radios }: { onSelect: (channel: Channel) => void; onConfigured?: () => void; hasSdr?: boolean; radios?: RadiosResponse | null }) {
  const [zip, setZip] = useState('');
  const [stations, setStations] = useState<Station[] | null>(null);
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const [gps, setGps] = useState(false);
  const [gpsLimit, setGpsLimit] = useState('10');
  const [auto, setAuto] = useState<{ running: boolean; status: string; endsAt: string | null; heard: number; added: number; error: string | null } | null>(null);
  const [autoSource, setAutoSource] = useState('gps');
  const [receiverId, setReceiverId] = useState('');
  const availableRadios = useMemo(() => radios?.devices.filter(d => d.attached && d.enabled) ?? [], [radios]);
  useEffect(() => { if (!availableRadios.some(d => d.id === receiverId)) setReceiverId(availableRadios[0]?.id ?? ''); }, [availableRadios, receiverId]);
  const [gpsStatus, setGpsStatus] = useState<{ status: string; count: number; error: string | null; radioZone?: boolean; revision?: number } | null>(null);
  const lastGpsRevision = useRef(0);
  useEffect(() => { fetch('/api/settings').then(r => r.json()).then(s => { setGps(s.GpsLocalStations === 'true'); setGpsLimit(s.GpsLocalStationLimit ?? '10'); }).catch(() => {}); }, []);
  useEffect(() => {
    if (!gps) { setGpsStatus(null); return; }
    const update = () => fetch('/api/local-stations/gps-status').then(r => r.json()).then(setGpsStatus).catch(() => setGpsStatus({ status: 'Status unavailable', count: 0, error: null }));
    update(); const timer = setInterval(update, 3000); return () => clearInterval(timer);
  }, [gps]);
  useEffect(() => {
    let active = true;
    const update = () => fetch('/api/local-stations/auto-configure').then(r => r.json()).then(data => { if (active && data && typeof data.status === 'string' && typeof data.running === 'boolean') setAuto(data); }).catch(() => {});
    update(); const timer = setInterval(update, 3000); return () => { active = false; clearInterval(timer); };
  }, []);
  useEffect(() => { if (auto?.status.startsWith('Complete:')) onConfigured?.(); }, [auto?.status, onConfigured]);
  const startAuto = async () => {
    try {
      const response = await fetch('/api/local-stations/auto-configure', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ useGps: autoSource === 'gps', zip, receiverId }) });
      if (!response.ok) throw new Error(await response.text());
      const status = await fetch('/api/local-stations/auto-configure'); setAuto(await status.json()); setError('');
    } catch (e) { setError(e instanceof Error ? e.message : 'Could not start auto-configuration.'); }
  };
  const cancelAuto = async () => { try { const r = await fetch('/api/local-stations/auto-configure', { method: 'DELETE' }); if (!r.ok) throw new Error(); } catch { setError('Could not cancel auto-configuration.'); } };
  useEffect(() => {
    if (gpsStatus?.radioZone && (gpsStatus.revision ?? 0) > lastGpsRevision.current) {
      lastGpsRevision.current = gpsStatus.revision ?? 0; onConfigured?.();
    }
  }, [gpsStatus, onConfigured]);
  const setGpsMode = async (enabled: boolean) => {
    try {
      const r = await fetch('/api/settings/GpsLocalStations', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(String(enabled)) });
      if (!r.ok) throw new Error();
      setGps(enabled); setError('');
    } catch { setError('Could not update GPS discovery.'); }
  };
  const saveGpsLimit = async () => {
    const value = Number(gpsLimit);
    if (!Number.isInteger(value) || value < 1 || value > 500) { setError('Enter a GPS channel count between 1 and 500.'); return; }
    try { const r = await fetch('/api/settings/GpsLocalStationLimit', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(String(value)) }); if (!r.ok) throw new Error(); setError(''); }
    catch { setError('Could not save GPS channel count.'); }
  };
  const search = async () => {
    setBusy(true); setError(''); setStations(null);
    try {
      const response = await fetch(`/api/local-stations?zip=${encodeURIComponent(zip)}`);
      if (!response.ok) throw new Error(await response.text());
      setStations(await response.json());
    } catch (e) { setError(e instanceof Error ? e.message : 'Station lookup failed.'); }
    finally { setBusy(false); }
  };
  return <Accordion disableGutters elevation={0} sx={{ mb: 2, border: 1, borderColor: 'divider', borderRadius: '8px !important', bgcolor: 'background.default', '&:before': { display: 'none' } }}>
    <AccordionSummary expandIcon={<ExpandMoreIcon />}><Box><Typography variant="subtitle2">Find local frequencies</Typography><Typography variant="body2" color="text.secondary">Search FCC licenses by ZIP code</Typography></Box></AccordionSummary>
    <AccordionDetails>
      <Alert severity="info" sx={{ mb: 2 }}>FCC licenses show authorized frequencies, not confirmed active channels. Check the mode before saving. The first search downloads FCC data and may take several minutes.</Alert>
      <FormControlLabel control={<Switch checked={gps} onChange={e => void setGpsMode(e.target.checked)} />} label={hasSdr ? 'Temporarily scan nearby frequencies using GPS' : 'Scan nearby frequencies using the radio GPS zone'} />
      <Typography variant="body2" color="text.secondary" sx={{ mb: 2 }}>{hasSdr ? 'Requires a GPS fix. Only frequencies with one supported mode inferred from FCC emission codes are scanned. Saved channels are kept.' : 'Requires a GPS fix. The radio scans a GPS zone; existing user channels in that zone are preserved. Only frequencies with one supported mode inferred from FCC emission codes are added.'}</Typography>
      <Box display="flex" alignItems="center" gap={1} sx={{ mb: 2 }}><TextField size="small" type="number" label="Closest GPS channels" value={gpsLimit} onChange={e => setGpsLimit(e.target.value)} inputProps={{ min: 1, max: 500, step: 1 }} sx={{ width: 190 }} /><Button onClick={() => void saveGpsLimit()}>Apply</Button></Box>
      {gps && <Alert severity={gpsStatus?.error ? 'error' : 'info'} sx={{ mb: 2 }}>{gpsStatus?.error ?? gpsStatus?.status ?? 'Starting GPS discovery'}{gpsStatus?.count ? ` · ${gpsStatus.count} ${gpsStatus.radioZone ? "radio" : "temporary"} channels` : ''}</Alert>}
      <Box display="flex" gap={1} alignItems="center"><TextField label="US ZIP code" size="small" value={zip} onChange={e => setZip(e.target.value)} inputProps={{ maxLength: 5 }} /><Button disabled={busy || !/^\d{5}$/.test(zip)} onClick={() => void search()}>Find stations</Button>{busy && <CircularProgress size={20} />}</Box>
      {hasSdr && <Box sx={{ mt: 2, p: 2, border: 1, borderColor: 'divider', borderRadius: 1 }}>
        <Typography variant="subtitle2">Auto-configure channels</Typography>
        <Typography variant="body2" color="text.secondary" sx={{ mb: 1 }}>Scan nearby licensed frequencies for 30 minutes and save those with heard audio. Saved channels are kept.</Typography>
        <Box display="flex" gap={1} flexWrap="wrap" alignItems="center">
          <TextField select size="small" label="Location" value={autoSource} onChange={e => setAutoSource(e.target.value)} sx={{ minWidth: 150 }} disabled={auto?.running}><MenuItem value="gps">GPS fix</MenuItem><MenuItem value="zip">ZIP code above</MenuItem></TextField>
          <TextField select size="small" label="Receiver" value={receiverId} onChange={e => setReceiverId(e.target.value)} sx={{ minWidth: 150 }} disabled={auto?.running || !availableRadios.length}>{availableRadios.map(d => <MenuItem key={d.id} value={d.id}>{d.label}</MenuItem>)}</TextField>
          {auto?.running ? <Button onClick={() => void cancelAuto()}>Cancel scan</Button> : <Button variant="outlined" disabled={!receiverId || (autoSource === 'zip' && !/^\d{5}$/.test(zip))} onClick={() => void startAuto()}>Start 30-minute scan</Button>}
        </Box>
        {auto && auto.status !== 'Idle' && <Alert severity={auto.error ? 'error' : 'info'} sx={{ mt: 1 }}>{auto.error ?? auto.status}{auto.running && ` · ${auto.heard} frequency/mode matches heard`}{auto.running && auto.endsAt && ` · ends ${new Date(auto.endsAt).toLocaleTimeString()}`}</Alert>}
      </Box>}
      {error && <Alert severity="error" sx={{ mt: 1 }}>{error}</Alert>}
      {stations && <><Typography variant="body2" sx={{ mt: 2 }}>{stations.length === 500 ? "Showing the 500 nearest licensed frequencies" : `${stations.length} licensed frequencies`} within 25 miles</Typography><List sx={{ maxHeight: 320, overflow: 'auto' }}>{stations.map((s, i) => <ListItem key={`${s.callSign}-${s.frequency}-${i}`} divider secondaryAction={<Button size="small" onClick={() => onSelect({ frequency: s.frequency, alphaTag: s.licensee, description: '', mode: s.mode ?? 'NFM', type: 'RM', tone: '', tag: '', license: s.callSign, avoid: false, lat: s.latitude, lon: s.longitude, range: 25, city: s.city, state: s.state })}>Add</Button>}><ListItemText primary={s.licensee} secondary={<>
        {`${s.frequency.toFixed(4)} MHz · ${s.callSign} · ${s.city}, ${s.state} · ${s.mode ?? "Mode uncertain"}`}
        <Box component="span" sx={{ display: 'block' }}>{s.emissions.length ? s.emissions.map(describeEmission).join(' / ') : 'No emission designator listed'}</Box>
      </>} /></ListItem>)}</List></>}
    </AccordionDetails>
  </Accordion>;
}
