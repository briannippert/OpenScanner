import { memo } from 'react';
import { Box, ButtonBase, Typography, Chip } from '@mui/material';
import PlayArrowIcon from '@mui/icons-material/PlayArrow';
import StopIcon from '@mui/icons-material/Stop';
import InboxIcon from '@mui/icons-material/Inbox';
import type { CallLog } from '../types';
import { CALL_GROUPS, callTypeLabel, groupOf } from '../lib/callTypes';
import { srcLabel, type NameFor } from '../lib/aliasLabels';
import EmptyState from '../components/common/EmptyState';
import { typography } from '../theme/tokens';

interface Props {
  calls: CallLog[];
  playingId: string | null;
  onPlay: (id: string, path: string, duration?: number, label?: string) => void;
  nameFor?: NameFor;
  /** Show at most this many (newest first). */
  limit?: number;
  dense?: boolean;
}

const time = (iso: string) => new Date(iso).toLocaleTimeString([], { hour: 'numeric', minute: '2-digit', second: '2-digit' });

/**
 * Recent transmissions as large rows: press one to play it (again to stop). The
 * transcription gets two full lines, which is what you actually read on a handheld.
 */
function DeckCallList({ calls, playingId, onPlay, nameFor, limit, dense }: Props) {
  const shown = limit ? calls.slice(0, limit) : calls;
  if (shown.length === 0) {
    return <EmptyState icon={<InboxIcon />} title="No transmissions yet" hint="Calls appear here as they are received." />;
  }
  return (
    <Box sx={{ display: 'flex', flexDirection: 'column', gap: 1 }}>
      {shown.map(log => {
        const playing = playingId === log.id;
        const canPlay = !!log.audio_path;
        const incident = log.insight?.isIncident ? log.insight : null;
        return (
          <ButtonBase
            key={log.id}
            focusRipple
            disabled={!canPlay}
            onClick={() => canPlay && onPlay(log.id, log.audio_path!, log.duration, log.alphaTag)}
            aria-label={`${playing ? 'Stop' : 'Play'} ${log.alphaTag} at ${time(log.timestamp)}`}
            sx={{
              display: 'flex', alignItems: 'flex-start', gap: 1.5, textAlign: 'left', width: '100%',
              p: dense ? 1.25 : 1.5, borderRadius: 2, border: '1px solid',
              borderColor: playing ? 'primary.main' : 'surface.border',
              borderLeft: incident ? `4px solid ${CALL_GROUPS[groupOf(incident.callType)].color}` : undefined,
              bgcolor: playing ? 'surface.overlay' : 'surface.raised',
            }}
          >
            <Box sx={{ mt: 0.25, color: playing ? 'primary.main' : canPlay ? 'text.secondary' : 'text.disabled', display: 'flex' }}>
              {playing ? <StopIcon fontSize="large" /> : <PlayArrowIcon fontSize="large" />}
            </Box>
            <Box sx={{ minWidth: 0, flex: 1 }}>
              <Box sx={{ display: 'flex', alignItems: 'baseline', gap: 1.5 }}>
                <Typography noWrap sx={{ fontWeight: 700, fontSize: '1.05rem', flexShrink: 1, minWidth: 0 }}>{log.alphaTag}</Typography>
                {log.sourceID != null && (
                  <Typography noWrap variant="body2" color="text.secondary">
                    {srcLabel(nameFor, log.sourceID, log.alphaTag, log.frequency)}
                  </Typography>
                )}
                <Box sx={{ flex: 1 }} />
                {log.detectedTone && <Chip size="small" color={log.detectedTone === 'EMRG' ? 'error' : 'warning'} label={log.detectedTone === 'EMRG' ? 'EMERGENCY' : 'TONE'} />}
                {incident && <Chip size="small" variant="outlined" label={callTypeLabel(incident.callType)} />}
                <Typography variant="body2" sx={{ fontFamily: typography.mono, color: 'text.secondary', flexShrink: 0 }}>
                  {time(log.timestamp)}{log.duration ? ` · ${Math.round(log.duration)}s` : ''}
                </Typography>
              </Box>
              <Typography
                sx={{
                  mt: 0.25, color: log.transcription ? 'text.primary' : 'text.disabled',
                  display: '-webkit-box', WebkitLineClamp: dense ? 1 : 2, WebkitBoxOrient: 'vertical', overflow: 'hidden',
                }}
              >
                {incident?.summary || log.transcription || (log.transcription === '' ? '(no speech)' : 'Transcribing…')}
              </Typography>
            </Box>
          </ButtonBase>
        );
      })}
    </Box>
  );
}

export default memo(DeckCallList);
