import { memo } from 'react';
import { Box, ButtonBase, Button, Typography } from '@mui/material';
import { alpha } from '@mui/material/styles';
import EditIcon from '@mui/icons-material/Edit';
import RadioIcon from '@mui/icons-material/Radio';
import type { Channel } from '../types';
import { sameFrequency } from '../lib/frequency';
import { canMonitor } from '../hooks/useMonitor';
import EmptyState from '../components/common/EmptyState';
import { typography } from '../theme/tokens';

interface Props {
  channels: Channel[];
  manualHold?: number;
  currentFrequency?: number;
  loaded: boolean;
  onManage: () => void;
  onHold: (ch: Channel) => void;
  onToggleAvoid: (ch: Channel) => void;
  /** Frequency whose squelch is held open, if any. */
  monitoring?: number | null;
  onMonitor?: (ch: Channel) => void;
}

/**
 * Channels as big tiles: press a tile to hold it (again to resume scanning). Four
 * columns fit comfortably at 1280px with room for a thumb.
 */
function DeckChannelGrid({ channels, manualHold, currentFrequency, loaded, onManage, onHold, onToggleAvoid, monitoring, onMonitor }: Props) {
  return (
    <Box sx={{ height: '100%', display: 'flex', flexDirection: 'column', gap: 1.5 }}>
      <Box sx={{ display: 'flex', alignItems: 'center', gap: 2 }}>
        <Typography variant="h6" sx={{ flex: 1 }}>
          Channels {loaded && <Typography component="span" color="text.secondary">({channels.length})</Typography>}
        </Typography>
        <Typography variant="body2" color="text.secondary">Press a channel to hold it</Typography>
        <Button variant="outlined" color="inherit" startIcon={<EditIcon />} onClick={onManage}>Manage</Button>
      </Box>

      {loaded && channels.length === 0 ? (
        <EmptyState icon={<RadioIcon />} title="No channels configured" hint="Use Manage to add frequencies." />
      ) : (
        <Box
          data-deck-scroll
          sx={{
            flex: 1, minHeight: 0, overflowY: 'auto', p: 0.5,
            display: 'grid', gridTemplateColumns: 'repeat(4, minmax(0, 1fr))', gridAutoRows: 'min-content', gap: 1.5,
          }}
        >
          {channels.map(ch => {
            const held = sameFrequency(manualHold, ch.frequency);
            const live = sameFrequency(currentFrequency, ch.frequency);
            return (
              <Box
                key={ch.frequency}
                sx={{
                  position: 'relative', borderRadius: 2, border: '2px solid',
                  borderColor: held ? 'warning.main' : live ? 'primary.main' : 'surface.border',
                  bgcolor: held ? (t) => alpha(t.palette.warning.main, 0.12) : 'surface.raised',
                  opacity: ch.avoid ? 0.55 : 1,
                }}
              >
                <ButtonBase
                  focusRipple
                  onClick={() => onHold(ch)}
                  aria-pressed={held}
                  aria-label={`${held ? 'Resume scanning from' : 'Hold'} ${ch.alphaTag}`}
                  sx={{
                    width: '100%', minHeight: 112, display: 'flex', flexDirection: 'column',
                    alignItems: 'flex-start', justifyContent: 'flex-start', textAlign: 'left', p: 1.75, pb: 6, borderRadius: 2,
                  }}
                >
                  <Typography noWrap sx={{ width: '100%', fontWeight: 700, fontSize: '1.15rem', color: held ? 'warning.main' : 'text.primary' }}>
                    {ch.alphaTag}
                  </Typography>
                  <Typography noWrap variant="body2" color="text.secondary" sx={{ width: '100%' }}>
                    {ch.description || ' '}
                  </Typography>
                  <Typography sx={{ mt: 0.5, fontFamily: typography.mono, color: 'primary.main' }}>
                    {ch.frequency} · {ch.mode}
                  </Typography>
                </ButtonBase>
                <Box sx={{ position: 'absolute', left: 12, right: 12, bottom: 8, display: 'flex', alignItems: 'center', gap: 1 }}>
                  {held && <Typography variant="caption" sx={{ color: 'warning.main', fontWeight: 700, flex: 1 }}>HOLDING</Typography>}
                  {!held && <Box sx={{ flex: 1 }} />}
                  {onMonitor && canMonitor(ch.mode) && (
                    <Button
                      size="small"
                      variant={sameFrequency(monitoring ?? undefined, ch.frequency) ? 'contained' : 'outlined'}
                      color={sameFrequency(monitoring ?? undefined, ch.frequency) ? 'info' : 'inherit'}
                      onClick={() => onMonitor(ch)}
                      aria-pressed={sameFrequency(monitoring ?? undefined, ch.frequency)}
                      aria-label={`Monitor ${ch.alphaTag}`}
                      sx={{ minHeight: 36, py: 0, px: 1.5, fontSize: '0.8rem' }}
                    >
                      Mon
                    </Button>
                  )}
                  <Button
                    size="small"
                    variant={ch.avoid ? 'contained' : 'outlined'}
                    color={ch.avoid ? 'error' : 'inherit'}
                    onClick={() => onToggleAvoid(ch)}
                    aria-pressed={ch.avoid}
                    aria-label={`${ch.avoid ? 'Stop avoiding' : 'Avoid'} ${ch.alphaTag}`}
                    sx={{ minHeight: 36, py: 0, px: 1.5, fontSize: '0.8rem' }}
                  >
                    {ch.avoid ? 'Avoided' : 'Avoid'}
                  </Button>
                </Box>
              </Box>
            );
          })}
        </Box>
      )}
    </Box>
  );
}

export default memo(DeckChannelGrid);
