import React, { memo, useEffect, useState } from 'react';
import {
  AppBar, Badge, Toolbar, Typography, Box, IconButton, Slider, Tooltip, Menu, MenuItem, ListItemIcon, ListItemText, ButtonBase,
} from '@mui/material';
import { alpha } from '@mui/material/styles';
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
import DashboardIcon from '@mui/icons-material/Dashboard';
import type { ScannerState } from '../../types';
import type { AppView } from '../../hooks/useAppView';
import { accent, surface, text, typography } from '../../theme/tokens';
import StatusChip from '../common/StatusChip';
import { SoloChip } from '../channels/Solo';

type Gps = ScannerState['gps'];

interface Props {
  view: AppView;
  onOpenLiveOps: () => void;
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

const MONO = typography.mono;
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
  view, onOpenLiveOps,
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

  // Mobile overflow menu retains every action so small viewports without AppRail stay complete.
  const paletteShortcut = /Mac|iPhone|iPad/.test(navigator.platform) ? '⌘K' : 'Ctrl+K';
  const actions = [
    ...(updateAvailable ? [{ label: 'Update available', icon: <SystemUpdateIcon color="warning" />, onClick: onOpenUpdate }] : []),
    { label: `Search commands (${paletteShortcut})`, icon: <SearchIcon />, onClick: onOpenPalette },
    ...(view !== 'live' ? [{ label: 'Live Ops', icon: <DashboardIcon />, onClick: onOpenLiveOps }] : []),
    ...(onOpenMap ? [{ label: 'Call Map', icon: <MapIcon />, onClick: onOpenMap }] : []),
    ...(onOpenReport ? [{ label: 'Daily Report, experimental', icon: <SummarizeIcon />, onClick: onOpenReport }] : []),
    { label: 'Statistics', icon: <InsightsIcon />, onClick: onOpenStats },
    { label: 'Fire Tone Outs', icon: <NotificationsActiveIcon />, onClick: onOpenFireTones },
    { label: 'Radio Aliases', icon: <BadgeIcon />, onClick: onOpenAliases },
    { label: 'Settings', icon: <SettingsIcon />, onClick: onOpenSettings },
    { label: isFullscreen ? 'Exit Fullscreen' : 'Fullscreen', icon: isFullscreen ? <FullscreenExitIcon /> : <FullscreenIcon />, onClick: onToggleFullscreen },
  ];

  const gpsTitle = gps
    ? gps.fix < 2
      ? `${gps.sats}${gps.satsVisible ? `/${gps.satsVisible}` : ''} SATS · NO FIX`
      : `${gps.sats}${gps.satsVisible ? `/${gps.satsVisible}` : ''} SATS · ${gps.lat.toFixed(4)}, ${gps.lon.toFixed(4)} · ALT ${Math.round(gps.alt * 3.28084)}ft · ${Math.round(gps.speed * 2.23694)} mph`
    : undefined;

  const volumeSlider = (
    <Slider
      size="small"
      value={volume}
      min={0}
      max={1}
      step={0.01}
      onChange={(_, value) => onVolumeChange(value as number)}
      aria-label="Volume"
      sx={{
        color: accent.main,
        '& .MuiSlider-thumb': {
          width: 11,
          height: 11,
          bgcolor: '#fff',
          border: `2px solid ${accent.main}`,
          '&:hover, &.Mui-focusVisible': { boxShadow: `0 0 0 6px ${alpha(accent.main, 0.2)}` },
        },
        '& .MuiSlider-rail': { opacity: 0.3 },
      }}
    />
  );

  return (
    <AppBar position="static">
      <Toolbar variant="dense" sx={{ minHeight: 48, gap: { xs: 0.75, sm: 1.5 }, px: { xs: 1.25, sm: 2 } }}>
        <Typography
          variant="h6"
          component="div"
          sx={{
            color: 'text.primary',
            fontWeight: 800,
            fontFamily: MONO,
            letterSpacing: { xs: 1, sm: 2.5 },
            fontSize: { xs: '0.98rem', sm: '1.05rem' },
            flexShrink: 0,
            mr: { xs: 'auto', sm: 0 },
          }}
        >
          OPEN<Box component="span" sx={{ color: 'primary.main' }}>SCANNER</Box>
        </Typography>

        {/* Desktop centered command search trigger */}
        <Box sx={{ flexGrow: 1, display: { xs: 'none', sm: 'flex' }, justifyContent: 'center', minWidth: 0, px: 1 }}>
          <ButtonBase
            onClick={onOpenPalette}
            aria-label={`Search commands (${paletteShortcut})`}
            sx={{
              width: '100%',
              maxWidth: 400,
              height: 30,
              px: 1.25,
              borderRadius: '8px',
              bgcolor: surface.base,
              border: `1px solid ${surface.border}`,
              display: 'flex',
              alignItems: 'center',
              gap: 1,
              color: text.disabled,
              fontSize: '0.78rem',
              justifyContent: 'flex-start',
              transition: 'border-color 140ms ease, color 140ms ease',
              '&:hover': { borderColor: surface.borderStrong, color: text.secondary },
            }}
          >
            <SearchIcon sx={{ fontSize: 15, flexShrink: 0 }} />
            <Box component="span" sx={{ overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }}>
              Search transcripts, channels, or commands…
            </Box>
            <Box
              component="kbd"
              sx={{
                display: { xs: 'none', md: 'block' },
                ml: 'auto',
                fontFamily: MONO,
                fontSize: '0.6875rem',
                fontWeight: 600,
                color: text.secondary,
                bgcolor: surface.raised,
                border: `1px solid ${surface.borderStrong}`,
                px: 0.75,
                py: '1px',
                borderRadius: '4px',
                flexShrink: 0,
              }}
            >
              {paletteShortcut}
            </Box>
          </ButtonBase>
        </Box>

        <Box sx={{ display: { xs: 'none', sm: 'block' }, flexShrink: 0 }}>
          <Tooltip title={isHardwareConnected ? `${deviceName || 'RTL-SDR Device'} (${devicePort || 'USB'})` : 'No Device Detected'}>
            <span>
              <StatusChip
                icon={isHardwareConnected ? <UsbIcon /> : <UsbOffIcon />}
                label={isHardwareConnected ? `${receiverName} READY` : `${receiverName} DISCONNECTED`}
                tone={isHardwareConnected ? 'success' : 'error'}
                sx={{ fontSize: 11 }}
              />
            </span>
          </Tooltip>
        </Box>

        {gps && (
          <Tooltip title={gpsTitle}>
            <Box sx={{
              display: { xs: 'none', lg: 'flex' }, alignItems: 'center', gap: 1.25, px: 1.25, py: 0.45,
              bgcolor: 'surface.base', borderRadius: 1.5, border: '1px solid', borderColor: 'surface.border',
              flexShrink: 0,
            }}>
              <Box sx={{ display: 'flex', alignItems: 'center', gap: 0.5 }}>
                <SatelliteAltIcon sx={{ fontSize: 14, color: (gps.satsVisible || 0) > 0 ? 'primary.main' : 'text.disabled' }} />
                <Typography variant="caption" sx={{ ...gpsMono, fontSize: '0.7rem', color: text.secondary }}>
                  {gps.sats}{gps.satsVisible ? `/${gps.satsVisible}` : ''} SATS
                </Typography>
              </Box>
              {gps.fix < 2 ? (
                <Typography variant="caption" sx={{ color: 'warning.main', fontWeight: 700, fontSize: 11 }}>NO FIX</Typography>
              ) : (
                <>
                  <Box sx={{ display: 'flex', alignItems: 'center', gap: 0.4 }}>
                    <LocationOnIcon sx={{ fontSize: 14, color: 'primary.main' }} />
                    <Typography variant="caption" sx={{ ...gpsMono, fontSize: '0.7rem' }}>{gps.lat.toFixed(4)}, {gps.lon.toFixed(4)}</Typography>
                  </Box>
                  <Box sx={{ display: { xs: 'none', xl: 'flex' }, alignItems: 'center', gap: 0.4 }}>
                    <Typography variant="caption" sx={{ color: 'text.secondary', fontSize: 11 }}>ALT</Typography>
                    <Typography variant="caption" sx={{ ...gpsMono, fontSize: '0.7rem' }}>{Math.round(gps.alt * 3.28084)}ft</Typography>
                  </Box>
                  <Box sx={{ display: { xs: 'none', xl: 'flex' }, alignItems: 'center', gap: 0.4 }}>
                    <SpeedIcon sx={{ fontSize: 14, color: 'primary.main' }} />
                    <Typography variant="caption" sx={{ ...gpsMono, fontSize: '0.7rem' }}>{Math.round(gps.speed * 2.23694)} mph</Typography>
                  </Box>
                </>
              )}
            </Box>
          </Tooltip>
        )}

        {/* Clock / GPS time */}
        <Box sx={{
          // No room for the clock beside RESUME on a phone, or beside the search box on a small tablet.
          px: { xs: 1, sm: 1.25 }, py: 0.45, display: { xs: manualHold ? 'none' : 'flex', sm: 'none', md: 'flex' }, alignItems: 'center', gap: 0.75,
          bgcolor: 'surface.base', borderRadius: 1.5, border: '1px solid', borderColor: 'surface.border',
          flexShrink: 0,
          '@media (max-width: 359.95px)': { display: 'none' },
        }}>
          {hasFix
            ? <SatelliteAltIcon sx={{ fontSize: 14, color: 'primary.main' }} />
            : <AccessTimeIcon sx={{ fontSize: 14, color: 'text.secondary' }} />}
          <Typography variant="caption" sx={{ ...gpsMono, color: text.primary, fontWeight: 700, fontSize: { xs: 11.5, sm: 12.5 } }}>
            {hasFix
              ? new Date(gps!.time).toLocaleTimeString([], { hour12: false })
              : <Clock />}
          </Typography>
        </Box>

        {manualHold && (
          <Box sx={{ display: 'flex', alignItems: 'center', gap: 0.75, flexShrink: 0 }}>
            <StatusChip label="HOLD" tone="warn" variant="filled" icon={<PauseIcon />} sx={{ display: { xs: 'none', md: 'flex' } }} />
            <StatusChip label="RESUME" tone="live" variant="filled" icon={<PlayArrowIcon />} onClick={onResume} />
          </Box>
        )}

        {updateAvailable && (
          <Tooltip title="A new version is available — click to update">
            <Box sx={{ display: { xs: 'none', sm: manualHold ? 'none' : 'block', md: 'block' }, flexShrink: 0 }}>
              <StatusChip label="UPDATE" tone="warn" variant="filled" icon={<SystemUpdateIcon />} onClick={onOpenUpdate} />
            </Box>
          </Tooltip>
        )}

        {/* Small screens have no room here; App shows it below the header instead. */}
        <Box sx={{ display: { xs: 'none', md: 'flex' }, minWidth: 0 }}><SoloChip /></Box>

        <Box sx={{ display: 'flex', alignItems: 'center', gap: 0.75, width: { xs: 'auto', sm: 118, md: 136 }, flexShrink: 0 }}>
          <Tooltip title={muted ? 'Unmute' : 'Mute'}>
            <IconButton
              size="small"
              onClick={toggleMute}
              aria-label={muted ? 'Unmute' : 'Mute'}
              aria-pressed={muted}
              sx={{ color: muted ? 'warning.main' : 'text.secondary', flexShrink: 0 }}
            >
              {muted ? <VolumeOffIcon sx={{ fontSize: 19 }} /> : <VolumeUpIcon sx={{ fontSize: 19 }} />}
            </IconButton>
          </Tooltip>
          <Box sx={{ display: { xs: 'none', sm: 'flex' }, flexGrow: 1, minWidth: 0 }}>{volumeSlider}</Box>
        </Box>

        {/* Mobile: overflow menu so these actions remain reachable without the desktop rail */}
        <Box sx={{ display: { xs: 'flex', sm: 'none' } }}>
          <IconButton color="inherit" aria-label="More actions" onClick={(e) => setMenuAnchor(e.currentTarget)}>
            <Badge variant="dot" color="warning" invisible={!updateAvailable}><MoreVertIcon /></Badge>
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
            {/* Not a menu item: its arrow keys move the slider, not the menu's focus. */}
            <Box component="li" role="none" onKeyDown={(e) => { if (e.key !== 'Escape') e.stopPropagation(); }}
              sx={{ display: 'flex', alignItems: 'center', gap: 2.5, pl: 2, pr: 3, py: 1 }}>
              <VolumeUpIcon sx={{ color: 'text.secondary' }} />
              {volumeSlider}
            </Box>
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
