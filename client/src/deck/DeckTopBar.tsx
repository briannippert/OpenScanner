import { memo } from 'react';
import { Box, IconButton, Slider, Typography, Badge, Tooltip } from '@mui/material';
import MenuIcon from '@mui/icons-material/Menu';
import VolumeUpIcon from '@mui/icons-material/VolumeUp';
import VolumeOffIcon from '@mui/icons-material/VolumeOff';
import UsbIcon from '@mui/icons-material/Usb';
import UsbOffIcon from '@mui/icons-material/UsbOff';
import type { ScannerState } from '../types';
import StatusChip, { type StatusTone } from '../components/common/StatusChip';
import { typography } from '../theme/tokens';

interface Props {
  state: ScannerState;
  volume: number;
  onVolumeChange: (v: number) => void;
  updateAvailable: boolean;
  onOpenMenu: () => void;
}

const STATUS_LABEL: Record<ScannerState['status'], string> = {
  SCANNING: 'Scanning',
  RECEIVING: 'Receiving',
  MONITORING: 'Monitoring',
  IDLE: 'Idle',
  DEBUG: 'RF debug',
};

const STATUS_TONE: Record<ScannerState['status'], StatusTone> = {
  SCANNING: 'info',
  RECEIVING: 'live',
  MONITORING: 'live',
  IDLE: 'muted',
  DEBUG: 'warn',
};

/** Always-visible status line: what the radio is doing, hardware, volume, menu. */
function DeckTopBar({ state, volume, onVolumeChange, updateAvailable, onOpenMenu }: Props) {
  const held = state.manualHoldFrequency != null;
  const freq = state.currentFrequency;
  const encryptedParallel = state.parallelChannels?.find(p => p.encryptedCall);
  const encrypted = encryptedParallel ? encryptedParallel.channel.alphaTag || encryptedParallel.encryptedCall : state.encryptedCall;
  return (
    <Box
      component="header"
      sx={{
        height: 64, flexShrink: 0, display: 'flex', alignItems: 'center', gap: 2, px: 2,
        bgcolor: 'surface.raised', borderBottom: '1px solid', borderColor: 'surface.border',
      }}
    >
      <StatusChip
        size="medium"
        variant="filled"
        tone={held ? 'warn' : STATUS_TONE[state.status]}
        label={held ? 'Hold' : STATUS_LABEL[state.status]}
        sx={{ minWidth: 112, fontSize: '0.95rem' }}
      />
      <Typography sx={{ fontFamily: typography.mono, fontSize: '1.6rem', fontWeight: 700, color: 'primary.main', minWidth: 150 }}>
        {freq ? freq.toFixed(4) : '———.————'}
      </Typography>
      <Box sx={{ minWidth: 0, flex: 1 }}>
        <Typography noWrap sx={{ fontWeight: 700, fontSize: '1.1rem' }}>
          {state.currentChannel?.alphaTag ?? (state.status === 'SCANNING' ? 'Scanning…' : '')}
        </Typography>
        {state.currentChannel?.description && (
          <Typography noWrap variant="body2" color="text.secondary">{state.currentChannel.description}</Typography>
        )}
      </Box>

      {encrypted && <StatusChip size="medium" tone="warn" label={`Encrypted: ${encrypted}`} />}

      <Tooltip title={state.isHardwareConnected ? (state.deviceName ?? 'SDR connected') : 'No SDR connected'}>
        <Box sx={{ display: 'flex', color: state.isHardwareConnected ? 'success.main' : 'error.main' }} aria-label="SDR status">
          {state.isHardwareConnected ? <UsbIcon /> : <UsbOffIcon />}
        </Box>
      </Tooltip>

      <Box sx={{ display: 'flex', alignItems: 'center', gap: 1.5, width: 220 }}>
        {volume === 0 ? <VolumeOffIcon color="disabled" /> : <VolumeUpIcon />}
        <Slider
          aria-label="Volume"
          value={Math.round(volume * 100)}
          onChange={(_, v) => onVolumeChange((v as number) / 100)}
          min={0}
          max={100}
          step={5}
        />
      </Box>

      <IconButton onClick={onOpenMenu} aria-label="Menu" sx={{ border: '1px solid', borderColor: 'surface.borderStrong' }}>
        <Badge color="warning" variant="dot" invisible={!updateAvailable}>
          <MenuIcon />
        </Badge>
      </IconButton>
    </Box>
  );
}

export default memo(DeckTopBar);
