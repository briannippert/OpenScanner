import { useState } from 'react';
import {
  Accordion,
  AccordionDetails,
  AccordionSummary,
  Alert,
  Box,
  Button,
  Checkbox,
  FormControlLabel,
  MenuItem,
  TextField,
  Typography,
} from '@mui/material';
import ExpandMoreIcon from '@mui/icons-material/ExpandMore';
import FileDownloadOutlinedIcon from '@mui/icons-material/FileDownloadOutlined';
import FileUploadOutlinedIcon from '@mui/icons-material/FileUploadOutlined';

import { readCsv, writeCsv } from '../../lib/channelCsv';
import { notifyGroupsChanged } from '../../hooks/useScanGroups';

export default function ChannelTransfer() {
  const [format, setFormat] = useState('json');
  const [keys, setKeys] = useState(false);
  const [mode, setMode] = useState('merge');
  const [file, setFile] = useState<File | null>(null);
  const [message, setMessage] = useState('');
  const [error, setError] = useState(false);
  const [busy, setBusy] = useState(false);
  const fail = (e: unknown) => {
    setError(true);
    setMessage(e instanceof Error ? e.message : 'Transfer failed.');
  };
  const exportFile = async () => {
    setBusy(true);
    setMessage('');
    try {
      const res = await fetch(`/api/channels/transfer?includeKeys=${keys}`);
      if (!res.ok) throw new Error(await res.text());
      const data = await res.json();
      const url = URL.createObjectURL(
        new Blob([format === 'csv' ? writeCsv(data.channels) : JSON.stringify(data, null, 2)], {
          type: format === 'csv' ? 'text/csv' : 'application/json',
        }),
      );
      const link = document.createElement('a');
      link.href = url;
      link.download = `openscanner-channels.${format}`;
      link.click();
      URL.revokeObjectURL(url);
    } catch (e) {
      fail(e);
    } finally {
      setBusy(false);
    }
  };
  const importFile = async () => {
    if (!file) return;
    if (
      mode === 'replace' &&
      !window.confirm('Replace all SDR channels with the channels in this file? DM-1701 channels are kept.')
    )
      return;
    setBusy(true);
    setMessage('');
    try {
      const text = await file.text();
      const data = file.name.toLowerCase().endsWith('.csv')
        ? { version: 1, channels: readCsv(text) }
        : JSON.parse(text);
      if (!data || data.version !== 1 || !Array.isArray(data.channels))
        throw new Error('This is not a version 1 OpenScanner channel file.');
      const res = await fetch('/api/channels/transfer', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ ...data, mode }),
      });
      if (!res.ok) throw new Error(await res.text());
      const result = await res.json();
      setError(false);
      setMessage(`Imported ${result.added} channels; skipped ${result.skipped} existing channels.`);
      notifyGroupsChanged();
    } catch (e) {
      fail(e);
    } finally {
      setBusy(false);
    }
  };
  const panel = { border: 1, borderColor: 'divider', borderRadius: 1, p: 2, minWidth: 0 };
  return (
    <Accordion
      disableGutters
      elevation={0}
      sx={{
        mb: 2,
        border: 1,
        borderColor: 'divider',
        borderRadius: '8px !important',
        bgcolor: 'background.default',
        '&:before': { display: 'none' },
      }}
    >
      <AccordionSummary
        expandIcon={<ExpandMoreIcon />}
        aria-controls="channel-transfer-content"
        id="channel-transfer-header"
      >
        <Box>
          <Typography variant="subtitle2">Import / export</Typography>
          <Typography variant="body2" color="text.secondary">
            Transfer SDR channels using CSV or JSON
          </Typography>
        </Box>
      </AccordionSummary>
      <AccordionDetails id="channel-transfer-content" sx={{ pt: 0 }}>
        <Box sx={{ display: 'grid', gridTemplateColumns: { xs: '1fr', sm: '1fr 1fr' }, gap: 1.5 }}>
          <Box sx={panel}>
            <Typography variant="subtitle2" gutterBottom>
              Export channels
            </Typography>
            <Typography variant="body2" color="text.secondary" sx={{ mb: 2 }}>
              Download all saved SDR channels.
            </Typography>
            <TextField
              select
              fullWidth
              size="small"
              label="File format"
              value={format}
              onChange={(e) => setFormat(e.target.value)}
            >
              <MenuItem value="json">JSON</MenuItem>
              <MenuItem value="csv">CSV</MenuItem>
            </TextField>
            <FormControlLabel
              sx={{ mt: 0.5 }}
              control={<Checkbox checked={keys} onChange={(e) => setKeys(e.target.checked)} />}
              label="Include encryption keys"
            />
            {keys && (
              <Alert severity="warning" sx={{ mb: 1 }}>
                This file will contain secret keys. Store and share it carefully.
              </Alert>
            )}
            <Box>
              <Button
                startIcon={<FileDownloadOutlinedIcon />}
                variant="outlined"
                disabled={busy}
                onClick={() => void exportFile()}
              >
                Export {format.toUpperCase()}
              </Button>
            </Box>
          </Box>
          <Box sx={panel}>
            <Typography variant="subtitle2" gutterBottom>
              Import channels
            </Typography>
            <Typography variant="body2" color="text.secondary" sx={{ mb: 2 }}>
              Add channels from a CSV or JSON file.
            </Typography>
            <TextField
              select
              fullWidth
              size="small"
              label="How to import"
              value={mode}
              onChange={(e) => setMode(e.target.value)}
            >
              <MenuItem value="merge">Merge with existing</MenuItem>
              <MenuItem value="replace">Replace SDR channels</MenuItem>
            </TextField>
            <Box sx={{ display: 'flex', alignItems: 'center', gap: 1, my: 1, minWidth: 0 }}>
              <Button component="label" size="small">
                Choose file
                <input
                  type="file"
                  hidden
                  accept=".csv,.json,application/json,text/csv"
                  onChange={(e) => setFile(e.target.files?.[0] ?? null)}
                />
              </Button>
              <Typography
                variant="body2"
                color="text.secondary"
                sx={{ overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }}
                title={file?.name}
              >
                {file?.name ?? 'No file chosen'}
              </Typography>
            </Box>
            <Button
              startIcon={<FileUploadOutlinedIcon />}
              variant="outlined"
              disabled={!file || busy}
              onClick={() => void importFile()}
            >
              Import channels
            </Button>
          </Box>
        </Box>
        {message && (
          <Alert sx={{ mt: 1.5 }} severity={error ? 'error' : 'success'}>
            {message}
          </Alert>
        )}
      </AccordionDetails>
    </Accordion>
  );
}
