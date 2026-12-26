import React, { memo, useState } from 'react';
import { Box, ButtonBase, Divider, IconButton, Tooltip, Typography } from '@mui/material';
import { alpha } from '@mui/material/styles';
import SensorsIcon from '@mui/icons-material/Sensors';
import DashboardIcon from '@mui/icons-material/Dashboard';
import MapIcon from '@mui/icons-material/Map';
import CrisisAlertIcon from '@mui/icons-material/CrisisAlert';
import InsightsIcon from '@mui/icons-material/Insights';
import SummarizeIcon from '@mui/icons-material/Summarize';
import NotificationsActiveIcon from '@mui/icons-material/NotificationsActive';
import BadgeIcon from '@mui/icons-material/Badge';
import SettingsIcon from '@mui/icons-material/Settings';
import FullscreenIcon from '@mui/icons-material/Fullscreen';
import FullscreenExitIcon from '@mui/icons-material/FullscreenExit';
import MenuOpenIcon from '@mui/icons-material/MenuOpen';
import MenuIcon from '@mui/icons-material/Menu';
import { accent, motion, status, surface, text, typography } from '../../theme/tokens';
import type { AppView } from '../../hooks/useAppView';

const MENU_EXPANDED_KEY = 'appMenuExpanded';

function initialExpanded() {
  try { return localStorage.getItem(MENU_EXPANDED_KEY) === 'true'; }
  catch { return false; }
}

interface Props {
  view: AppView;
  onOpenLiveOps: () => void;
  isFullscreen: boolean;
  onToggleFullscreen: () => void;
  onOpenFireTones: () => void;
  onOpenSettings: () => void;
  onOpenStats: () => void;
  onOpenAliases: () => void;
  onOpenMap?: () => void;
  onOpenIncidents?: () => void;
  onOpenReport?: () => void;
  /** Highlights the Settings icon when an update is available. */
  updateAvailable?: boolean;
}

interface RailAction {
  label: string;
  visibleLabel?: string;
  icon: React.ReactNode;
  onClick?: () => void;
  active?: boolean;
  badgeColor?: string;
}

/**
 * Desktop navigation rail with an optional labeled view.
 */
const AppRail: React.FC<Props> = ({
  view, onOpenLiveOps, isFullscreen, onToggleFullscreen, onOpenFireTones, onOpenSettings, onOpenStats,
  onOpenAliases, onOpenMap, onOpenIncidents, onOpenReport, updateAvailable = false,
}) => {
  const [expanded, setExpanded] = useState(initialExpanded);
  const toggleExpanded = () => {
    const next = !expanded;
    setExpanded(next);
    try { localStorage.setItem(MENU_EXPANDED_KEY, String(next)); } catch { /* storage unavailable */ }
  };

  const topActions: RailAction[] = [
    { label: 'Live Ops', icon: <DashboardIcon fontSize="small" />, onClick: onOpenLiveOps, active: view === 'live' },
    ...(onOpenMap ? [{ label: 'Call Map', icon: <MapIcon fontSize="small" />, onClick: onOpenMap, active: view === 'map' }] : []),
    ...(onOpenIncidents ? [{ label: 'Incidents', icon: <CrisisAlertIcon fontSize="small" />, onClick: onOpenIncidents, active: view === 'incidents' }] : []),
    { label: 'Statistics', icon: <InsightsIcon fontSize="small" />, onClick: onOpenStats, active: view === 'stats' },
    ...(onOpenReport ? [{ label: 'Daily Report, experimental', visibleLabel: 'Daily Report', icon: <SummarizeIcon fontSize="small" />, onClick: onOpenReport, active: view === 'report' }] : []),
    {
      label: 'Fire Tone Outs',
      icon: <NotificationsActiveIcon fontSize="small" />,
      onClick: onOpenFireTones,
    },
    { label: 'Radio Aliases', icon: <BadgeIcon fontSize="small" />, onClick: onOpenAliases },
  ];

  const bottomActions: RailAction[] = [
    {
      label: isFullscreen ? 'Exit Fullscreen' : 'Fullscreen',
      icon: isFullscreen ? <FullscreenExitIcon fontSize="small" /> : <FullscreenIcon fontSize="small" />,
      onClick: onToggleFullscreen,
    },
    {
      label: 'Settings',
      icon: <SettingsIcon fontSize="small" />,
      onClick: onOpenSettings,
      badgeColor: updateAvailable ? status.warn : undefined,
    },
  ];

  const renderBtn = (a: RailAction) => (
    <Tooltip title={a.label} placement="right" disableHoverListener={expanded} disableFocusListener={expanded} key={a.label}>
      <ButtonBase
        onClick={a.onClick}
        aria-label={a.label}
        aria-current={a.active ? 'page' : undefined}
        sx={{
          position: 'relative', display: 'flex', alignItems: 'center',
          justifyContent: expanded ? 'flex-start' : 'center',
          width: '100%', minHeight: 40, px: expanded ? 1 : 0,
          borderRadius: '9px', textAlign: 'left', whiteSpace: 'nowrap',
          color: a.active ? accent.main : text.secondary,
          bgcolor: a.active ? alpha(accent.main, 0.12) : 'transparent',
          '&:hover': {
            bgcolor: a.active ? alpha(accent.main, 0.18) : surface.raised,
            color: a.active ? accent.bright : text.primary,
          },
        }}
      >
        {a.active && (
          <Box
            aria-hidden
            sx={{
              position: 'absolute', left: expanded ? -5 : -8, top: 8, bottom: 8, width: 3,
              borderRadius: '0 3px 3px 0', bgcolor: accent.main,
            }}
          />
        )}
        <Box
          sx={{
            position: 'relative', display: 'grid', placeItems: 'center',
            width: 36, height: 36, flexShrink: 0,
          }}
        >
          {a.icon}
          {a.badgeColor && (
            <Box
              aria-hidden
              sx={{
                position: 'absolute', top: 4, right: 3, width: 7, height: 7,
                borderRadius: '50%', bgcolor: a.badgeColor, border: '1.5px solid #0E121A',
                pointerEvents: 'none',
              }}
            />
          )}
        </Box>
        {expanded && (
          <Typography component="span" sx={{ ml: 0.75, fontSize: 13, fontWeight: a.active ? 700 : 500, overflow: 'hidden', textOverflow: 'ellipsis' }}>
            {a.visibleLabel ?? a.label}
          </Typography>
        )}
      </ButtonBase>
    </Tooltip>
  );

  return (
    <Box
      component="nav"
      aria-label="Primary navigation"
      sx={{
        display: { xs: 'none', sm: 'flex' },
        flexDirection: 'column',
        alignItems: 'stretch',
        width: expanded ? 216 : 52,
        boxSizing: 'border-box',
        flexShrink: 0,
        py: 1.25, px: 1,
        gap: 0.75,
        bgcolor: '#0E121A',
        borderRight: `1px solid ${surface.border}`,
        overflowX: 'hidden', overflowY: 'auto',
        transition: `width ${motion.base} ${motion.easing}`,
        '@media (prefers-reduced-motion: reduce)': { transition: 'none' },
      }}
    >
      <Box sx={{ display: 'flex', alignItems: 'center', justifyContent: expanded ? 'space-between' : 'center', minHeight: 36, mb: 0.75 }}>
        {expanded && (
          <Box sx={{ display: 'flex', alignItems: 'center', gap: 1, minWidth: 0 }}>
            <SensorsIcon sx={{ fontSize: 20, color: accent.main, flexShrink: 0 }} />
            <Typography sx={{ fontFamily: typography.mono, fontSize: 12, fontWeight: 800, letterSpacing: 0.5, whiteSpace: 'nowrap' }}>
              OPENSCANNER
            </Typography>
          </Box>
        )}
        <Tooltip title={expanded ? 'Collapse menu' : 'Expand menu'} placement="right">
          <IconButton
            onClick={toggleExpanded}
            aria-label={expanded ? 'Collapse menu' : 'Expand menu'}
            aria-expanded={expanded}
            size="small"
            sx={{ width: 36, height: 36, flexShrink: 0, color: text.secondary }}
          >
            {expanded ? <MenuOpenIcon fontSize="small" /> : <MenuIcon fontSize="small" />}
          </IconButton>
        </Tooltip>
      </Box>

      {topActions.map(renderBtn)}

      <Box sx={{ flexGrow: 1 }} />
      <Divider sx={{ mx: expanded ? 0.5 : 0, my: 0.5 }} />
      {bottomActions.map(renderBtn)}
    </Box>
  );
};

export default memo(AppRail);
