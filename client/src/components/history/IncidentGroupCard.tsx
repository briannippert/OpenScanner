import { memo, useState } from 'react';
import { Box, ButtonBase, Collapse, Typography } from '@mui/material';
import { alpha } from '@mui/material/styles';
import ExpandLess from '@mui/icons-material/ExpandLess';
import ExpandMore from '@mui/icons-material/ExpandMore';
import LayersIcon from '@mui/icons-material/Layers';
import { CALL_GROUPS, callTypeLabel, groupOf } from '../../lib/callTypes';
import { status, surface, text } from '../../theme/tokens';
import type { IncidentGroup } from './logGrouping';
import { formatLogTime, monoFont, type LogNodeProps } from './logShared';
import LogItem from './LogItem';
import TenCodeText from './TenCodeText';

type Props = {
  group: IncidentGroup;
} & LogNodeProps;

function IncidentGroupCardInner({ group, playingId, onPlay, onDelete, onFavoriteToggle }: Props) {
  const [open, setOpen] = useState(true);
  const groupColor = group.hasEmergency
    ? status.error
    : CALL_GROUPS[groupOf(group.callType)].color;

  return (
    <Box
      data-testid={`incident-group-${group.key}`}
      sx={{
        mx: 1,
        my: 0.75,
        borderRadius: '9px',
        bgcolor: alpha(groupColor, 0.04),
        border: `1px solid ${alpha(groupColor, 0.28)}`,
        borderLeft: `3px solid ${groupColor}`,
        overflow: 'hidden',
      }}
    >
      <ButtonBase
        onClick={() => setOpen(o => !o)}
        aria-expanded={open}
        sx={{
          width: '100%',
          display: 'flex',
          alignItems: 'center',
          justifyContent: 'space-between',
          gap: 1,
          px: 1.25,
          py: 0.85,
          textAlign: 'left',
          bgcolor: alpha(groupColor, 0.06),
          borderBottom: open ? `1px solid ${surface.border}` : 'none',
          '&:hover': { bgcolor: alpha(groupColor, 0.1) },
        }}
      >
        <Box sx={{ display: 'flex', alignItems: 'center', gap: 0.75, flexWrap: 'wrap', minWidth: 0, flex: 1 }}>
          <LayersIcon sx={{ fontSize: 15, color: groupColor, flexShrink: 0 }} />
          {group.hasEmergency && (
            <Box component="span" sx={{
              ...monoFont, fontSize: '0.6875rem', fontWeight: 700, px: 0.6, py: '1px', borderRadius: '4px',
              bgcolor: status.error, color: '#fff',
            }}>! EMRG</Box>
          )}
          {group.toneOut && (
            <Box component="span" sx={{
              ...monoFont, fontSize: '0.6875rem', fontWeight: 700, px: 0.6, py: '1px', borderRadius: '4px',
              color: status.warn, bgcolor: alpha(status.warn, 0.14), border: `1px solid ${alpha(status.warn, 0.4)}`,
            }}>{group.toneOut}</Box>
          )}
          <Box component="span" sx={{
            fontSize: '0.6875rem', fontWeight: 700, px: 0.7, py: '1px', borderRadius: '4px',
            color: text.primary, bgcolor: alpha(groupColor, 0.18), border: `1px solid ${alpha(groupColor, 0.45)}`,
          }}>
            {callTypeLabel(group.callType)}
          </Box>
          <Typography sx={{ fontSize: '0.82rem', fontWeight: 700, color: text.primary, minWidth: 0 }} noWrap>
            {group.headline}
          </Typography>
          {group.status && (
            <Box component="span" sx={{
              ...monoFont, fontSize: '0.6875rem', fontWeight: 600, px: 0.6, py: '1px', borderRadius: '4px',
              color: text.secondary, bgcolor: surface.raised, border: `1px solid ${surface.border}`,
            }}>
              {group.status}
            </Box>
          )}
        </Box>

        <Box sx={{ display: 'flex', alignItems: 'center', gap: 1, flexShrink: 0 }}>
          <Typography sx={{ ...monoFont, fontSize: '0.6875rem', color: text.secondary }}>
            {group.calls.length} calls · {formatLogTime(group.calls[0].timestamp)}
          </Typography>
          {open ? <ExpandLess sx={{ fontSize: 18, color: text.secondary }} /> : <ExpandMore sx={{ fontSize: 18, color: text.secondary }} />}
        </Box>
      </ButtonBase>

      <Collapse in={open}>
        {(group.summary?.summary || group.units.length > 0) && (
          <Box sx={{
            px: 1.5, py: 0.7, borderBottom: `1px solid ${alpha(surface.border, 0.7)}`,
            bgcolor: alpha(surface.base, 0.45), display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: 0.75,
          }}>
            {group.summary?.summary && (
              <Typography sx={{ fontSize: '0.75rem', color: text.secondary, flex: '1 1 240px' }}>
                <TenCodeText text={group.summary.summary} alphaTag={group.calls[0].alphaTag} frequency={group.calls[0].frequency} />
              </Typography>
            )}
            {group.units.length > 0 && (
              <Box sx={{ display: 'flex', gap: 0.5, flexWrap: 'wrap' }}>
                {group.units.slice(0, 6).map(u => (
                  <Box key={u} component="span" sx={{
                    ...monoFont, fontSize: '0.6875rem', px: 0.6, py: '1px', borderRadius: '4px',
                    color: status.warn, bgcolor: alpha(status.warn, 0.1), border: `1px solid ${alpha(status.warn, 0.25)}`,
                  }}>
                    {u}
                  </Box>
                ))}
              </Box>
            )}
          </Box>
        )}
        <Box>
          {group.calls.map(log => (
            <LogItem
              key={log.id}
              log={log}
              playingId={playingId}
              onPlay={onPlay}
              onDelete={onDelete}
              onFavoriteToggle={onFavoriteToggle}
            />
          ))}
        </Box>
      </Collapse>
    </Box>
  );
}

const IncidentGroupCard = memo(IncidentGroupCardInner);
export default IncidentGroupCard;
