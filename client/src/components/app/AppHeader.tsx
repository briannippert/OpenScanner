import React, { memo, useEffect, useState } from 'react';
import {
  AppBar, Toolbar, Typography, Box, IconButton, Slider, Tooltip, Menu, MenuItem, ListItemIcon, ListItemText,
} from '@mui/material';
import PlayArrowIcon from '@mui/icons-material/PlayArrow';
import PauseIcon from '@mui/icons-material/Pause';
import LocationOnIcon from '@mui/icons-material/LocationOn';
import SpeedIcon from '@mui/icons-material/Speed';
import SatelliteAltIcon from '@mui/icons-material/SatelliteAlt';
import AccessTimeIcon from '@mui/icons-material/AccessTime';
import UsbIcon from '@mui/icons-material/Usb';
import UsbOffIcon from '@mui/icons-material/UsbOff';
import NotificationsActiveIcon from '@mui/icons-material/NotificationsActive';
import FullscreenIcon from '@mui/icons-material/Fullscreen';
import FullscreenExitIcon from '@mui/icons-material/FullscreenExit';
import SettingsIcon from '@mui/icons-material/Settings';
import VolumeUpIcon from '@mui/icons-material/VolumeUp';
import VolumeOffIcon from '@mui/icons-material/VolumeOff';
import SearchIcon from '@mui/icons-material/Search';
import MoreVertIcon from '@mui/icons-material/MoreVert';
import SystemUpdateIcon from '@mui/icons-material/SystemUpdate';
import BadgeIcon from '@mui/icons-material/Badge';
import MapIcon from '@mui/icons-material/Map';
import SummarizeIcon from '@mui/icons-material/Summarize';
import InsightsIcon from '@mui/icons-material/Insights';
import type { ScannerState } from '../../types';
import StatusChip from '../common/StatusChip';

type Gps = ScannerState['gps'];

interface Props {
  // Only the slices of scanner state the header shows, so it can skip the (up to ten a
  // second) state updates that change none of them.
  isHardwareConnected?: boolean;
  /** "SDR", or the radio's name. */
  receiverName?: string;
  deviceName?: string;
  devicePort?: string;
  gps?: Gps;
  volume: number;
  onVolumeChange: (v: number) => void;
  manualHold?: number;
  onResume: () => void;
  isFullscreen: boolean;
  onToggleFullscreen: () => void;
  onOpenFireTones: () => void;
  onOpenSettings: () => void;
  onOpenStats: () => void;
  onOpenAliases: () => void;
  updateAvailable?: boolean;
  onOpenUpdate: () => void;
  onOpenPalette: () => void;
  /** Opens the call map in a new tab; the action is hidden when undefined (AI off). */
  onOpenMap?: () => void;
  /** Opens the daily AI report in a new tab; hidden when undefined (AI off). */
  onOpenReport?: () => void;
}

const MONO = '"Roboto Mono", ui-monospace, SFMono-Regular, Menlo, monospace';
const PRE_MUTE_KEY = 'scannerVolumeBeforeMute';
const gpsMono = { fontFamily: MONO, color: 'text.primary' } as const;

/** Wall clock. Owns its one-second timer so the tick re-renders only this text. */
const Clock = () => {
  const [now, setNow] = useState(() => new Date());
  useEffect(() => {
    const timer = setInterval(() => setNow(new Date()), 1000);
    return () => clearInterval(timer);
  }, []);
  return <>{now.toLocaleTimeString([], { hour12: false })}</>;
};

const AppHeader: React.FC<Props> = ({
  isHardwareConnected, receiverName = 'SDR', deviceName, devicePort, gps, volume, onVolumeChange, manualHold, onResume,
  isFullscreen, onToggleFullscreen, onOpenFireTones, onOpenSettings, onOpenStats,
  onOpenAliases, updateAvailable, onOpenUpdate, onOpenPalette, onOpenMap, onOpenReport,
}) => {
  const [menuAnchor, setMenuAnchor] = useState<null | HTMLElement>(null);
  const hasFix = gps?.time && gps.fix >= 2;

  // Mute remembers the level to come back to, across reloads too (volume itself is persisted).
  const muted = volume === 0;
  const toggleMute = () => {
    if (!muted) {
      try { localStorage.setItem(PRE_MUTE_KEY, String(volume)); } catch { /* storage unavailable */ }
      onVolumeChange(0);
      return;
    }
    let previous = NaN;
    try { previous = parseFloat(localStorage.getItem(PRE_MUTE_KEY) ?? ''); } catch { /* storage unavailable */ }
    onVolumeChange(previous > 0 && previous <= 1 ? previous : 1);
  };

  // The toolbar actions, shared between the desktop icon row and the mobile menu.
  // Kept to what is used day to day: Software Update and the diagnostic tools
  // (System Debug, RF Spectrum Debug) are pages of Settings. The UPDATE chip below
  // is the "there's something waiting" nudge and goes straight to that page.
  const paletteShortcut = /Mac|iPhone|iPad/.test(navigator.platform) ? '⌘K' : 'Ctrl+K';
  const actions = [
    { label: `Search commands (${paletteShortcut})`, icon: <SearchIcon />, onClick: onOpenPalette },
    ...(onOpenMap ? [{ label: 'Call Map (new tab)', icon: <MapIcon />, onClick: onOpenMap }] : []),
    ...(onOpenReport ? [{ label: 'Daily Report, experimental (new tab)', icon: <SummarizeIcon />, onClick: onOpenReport }] : []),
    { label: 'Statistics', icon: <InsightsIcon />, onClick: onOpenStats },
    { label: 'Fire Tone Outs', icon: <NotificationsActiveIcon />, onClick: onOpenFireTones },
    { label: 'Radio Aliases', icon: <BadgeIcon />, onClick: onOpenAliases },
    { label: 'Settings', icon: <SettingsIcon />, onClick: onOpenSettings },
    { label: isFullscreen ? 'Exit Fullscreen' : 'Fullscreen', icon: isFullscreen ? <FullscreenExitIcon /> : <FullscreenIcon />, onClick: onToggleFullscreen },
  ];

  return (
    <AppBar position="static">
      <Toolbar variant="dense">
        <Typography
          variant="h6"
          component="div"
          sx={{
            flexGrow: 1, color: 'primary.main', fontWeight: 900,
            fontFamily: MONO,
            letterSpacing: { xs: 1, sm: 3 }, fontSize: { xs: '1.1rem', sm: '1.25rem' },
          }}
        >
          OPENSCANNER
        </Typography>

        <Box sx={{ mr: 2, display: { xs: 'none', sm: 'block' } }}>
          <Tooltip title={isHardwareConnected ? `${deviceName || 'RTL-SDR Device'} (${devicePort || 'USB'})` : 'No Device Detected'}>
            <span>
              <StatusChip
                icon={isHardwareConnected ? <UsbIcon /> : <UsbOffIcon />}
                label={isHardwareConnected ? `${receiverName} READY` : `${receiverName} DISCONNECTED`}
                tone={isHardwareConnected ? 'success' : 'error'}
                sx={{ fontSize: 10 }}
              />
            </span>
          </Tooltip>
        </Box>

        {/* Clock / GPS time */}
        <Box sx={{
          mr: { xs: 1, sm: 3 }, px: { xs: 1, sm: 2 }, py: 0.5, display: 'flex', alignItems: 'center', gap: 1,
          bgcolor: 'surface.base', borderRadius: 1.5, border: '1px solid', borderColor: 'surface.border',
        }}>
          {hasFix
            ? <SatelliteAltIcon sx={{ fontSize: 16, color: 'primary.main' }} />
            : <AccessTimeIcon sx={{ fontSize: 16, color: 'text.secondary' }} />}
          <Typography variant="caption" sx={{ ...gpsMono, color: 'primary.main', fontWeight: 700, fontSize: { xs: 12, sm: 14 } }}>
            {hasFix
              ? new Date(gps!.time).toLocaleTimeString([], { hour12: false })
              : <Clock />}
          </Typography>
        </Box>

        {gps && (
          <Box sx={{
            display: { xs: 'none', md: 'flex' }, alignItems: 'center', gap: 2, mr: 3, px: 2, py: 0.5,
            bgcolor: 'surface.base', borderRadius: 1.5, border: '1px solid', borderColor: 'surface.border',
          }}>
            <Box sx={{ display: 'flex', alignItems: 'center', gap: 0.5 }}>
              <SatelliteAltIcon sx={{ fontSize: 16, color: (gps.satsVisible || 0) > 0 ? 'primary.main' : 'text.disabled' }} />
              <Typography variant="caption" sx={gpsMono}>
                {gps.sats}{gps.satsVisible ? `/${gps.satsVisible}` : ''} SATS
              </Typography>
            </Box>
            {gps.fix < 2 ? (
              <Typography variant="caption" sx={{ color: 'warning.main', fontWeight: 700, fontSize: 10 }}>NO FIX</Typography>
            ) : (
              <>
                <Box sx={{ display: 'flex', alignItems: 'center', gap: 0.5 }}>
                  <LocationOnIcon sx={{ fontSize: 16, color: 'primary.main' }} />
                  <Typography variant="caption" sx={gpsMono}>{gps.lat.toFixed(4)}, {gps.lon.toFixed(4)}</Typography>
                </Box>
                <Box sx={{ display: 'flex', alignItems: 'center', gap: 0.5 }}>
                  <Typography variant="caption" sx={{ color: 'text.secondary', fontSize: 10 }}>ALT</Typography>
                  <Typography variant="caption" sx={gpsMono}>{Math.round(gps.alt * 3.28084)}ft</Typography>
                </Box>
                <Box sx={{ display: 'flex', alignItems: 'center', gap: 0.5 }}>
                  <SpeedIcon sx={{ fontSize: 16, color: 'primary.main' }} />
                  <Typography variant="caption" sx={gpsMono}>{Math.round(gps.speed * 2.23694)} mph</Typography>
                </Box>
              </>
            )}
          </Box>
        )}

        {manualHold && (
          <Box sx={{ display: 'flex', alignItems: 'center', gap: 1 }}>
            <StatusChip label="HOLD" tone="warn" variant="filled" icon={<PauseIcon />} sx={{ display: { xs: 'none', sm: 'flex' } }} />
            <StatusChip label="RESUME" tone="live" variant="filled" icon={<PlayArrowIcon />} onClick={onResume} />
          </Box>
        )}

        {updateAvailable && (
          <Tooltip title="A new version is available — click to update">
            <Box sx={{ mr: { xs: 1, sm: 2 } }}>
              <StatusChip label="UPDATE" tone="warn" variant="filled" icon={<SystemUpdateIcon />} onClick={onOpenUpdate} />
            </Box>
          </Tooltip>
        )}

        <Box sx={{ ml: 2, display: 'flex', alignItems: 'center', gap: 1, width: { xs: 96, sm: 132, md: 162 } }}>
          <Tooltip title={muted ? 'Unmute' : 'Mute'}>
            <IconButton
              size="small"
              onClick={toggleMute}
              aria-label={muted ? 'Unmute' : 'Mute'}
              aria-pressed={muted}
              sx={{ color: muted ? 'warning.main' : 'text.secondary', flexShrink: 0 }}
            >
              {muted ? <VolumeOffIcon sx={{ fontSize: 20 }} /> : <VolumeUpIcon sx={{ fontSize: 20 }} />}
            </IconButton>
          </Tooltip>
          <Slider
            size="small"
            value={volume}
            min={0}
            max={1}
            step={0.01}
            onChange={(_, value) => onVolumeChange(value as number)}
            aria-label="Volume"
            sx={{
              color: 'primary.main',
              '& .MuiSlider-thumb': { width: 12, height: 12 },
              '& .MuiSlider-rail': { opacity: 0.3 },
            }}
          />
        </Box>

        {/* Desktop: action icons grouped into a single toolbar pill */}
        <Box
          sx={{
            display: { xs: 'none', sm: 'flex' },
            alignItems: 'center',
            gap: 0.25,
            ml: 2,
            px: 0.5,
            bgcolor: 'surface.base',
            border: '1px solid',
            borderColor: 'surface.border',
            borderRadius: 999,
          }}
        >
          {actions.map((a) => (
            <Tooltip title={a.label} key={a.label}>
              <IconButton color="inherit" size="small" onClick={a.onClick} aria-label={a.label}>
                {a.icon}
              </IconButton>
            </Tooltip>
          ))}
        </Box>

        {/* Mobile: overflow menu so these actions remain reachable */}
        <Box sx={{ display: { xs: 'flex', sm: 'none' } }}>
          <IconButton color="inherit" aria-label="More actions" onClick={(e) => setMenuAnchor(e.currentTarget)}>
            <MoreVertIcon />
          </IconButton>
          <Menu anchorEl={menuAnchor} open={!!menuAnchor} onClose={() => setMenuAnchor(null)}>
            {actions.map((a) => (
              <MenuItem
                key={a.label}
                onClick={() => { setMenuAnchor(null); a.onClick(); }}
              >
                <ListItemIcon sx={{ color: 'text.secondary' }}>{a.icon}</ListItemIcon>
                <ListItemText>{a.label}</ListItemText>
              </MenuItem>
            ))}
          </Menu>
        </Box>
      </Toolbar>
    </AppBar>
  );
};

// The server sends a fresh gps object with every state update, so compare it by value.
const GPS_KEYS = ['lat', 'lon', 'alt', 'speed', 'time', 'fix', 'sats', 'satsVisible'] as const;
const sameGps = (a: Gps, b: Gps) =>
  a === b || (!!a && !!b && GPS_KEYS.every(k => a[k] === b[k]));

export default memo(AppHeader, (prev, next) => {
  for (const key of Object.keys(next) as (keyof Props)[]) {
    if (key !== 'gps' && prev[key] !== next[key]) return false;
  }
  return sameGps(prev.gps, next.gps);
});
