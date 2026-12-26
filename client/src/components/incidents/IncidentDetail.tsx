import { memo, useEffect, useRef } from 'react';
import { Box, IconButton, Tooltip, Typography } from '@mui/material';
import { alpha } from '@mui/material/styles';
import CloseIcon from '@mui/icons-material/Close';
import PlayArrowIcon from '@mui/icons-material/PlayArrow';
import StopIcon from '@mui/icons-material/Stop';
import { CALL_GROUPS, callTypeLabel, groupOf } from '../../lib/callTypes';
import { isOver, QUIET_MS, type BoardIncident } from '../../lib/incidentBoard';
import { accent, status, surface, text, typography } from '../../theme/tokens';
import TenCodeText from '../history/TenCodeText';
import { incidentUnits } from '../history/logGrouping';
import type { IncidentCall } from '../../types';
import { pretty, statusColor } from './statusStyle';

interface Props {
  incident: BoardIncident;
  town: { town: string; guess: boolean };
  now: number;
  /** The call the keys act on, or null for the newest. */
  callId: string | null;
  playingId: string | null;
  onSelectCall: (id: string) => void;
  onPlay: (call: IncidentCall) => void;
  onClose: () => void;
}

const clock = (iso: string) => {
  const t = Date.parse(iso);
  return Number.isNaN(t) ? iso : new Date(t).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit', second: '2-digit' });
};

const Heading = ({ children }: { children: React.ReactNode }) => (
  <Typography component="h3" sx={{ fontSize: 13, fontWeight: 700, mt: 2, mb: 0.75 }}>{children}</Typography>
);

const Field = ({ label, children }: { label: string; children: React.ReactNode }) => (
  <Box sx={{ display: 'contents' }}>
    <Box component="dt" sx={{ color: text.secondary }}>{label}</Box>
    <Box component="dd" sx={{ m: 0, minWidth: 0, overflowWrap: 'anywhere' }}>{children}</Box>
  </Box>
);

/** Everything known about one incident, with its calls oldest first. */
function IncidentDetail({ incident: inc, town, now, callId, playingId, onSelectCall, onPlay, onClose }: Props) {
  const listRef = useRef<HTMLUListElement>(null);
  useEffect(() => {
    if (callId) listRef.current?.querySelector('[aria-current=true]')?.scrollIntoView?.({ block: 'nearest' });
  }, [callId]);

  const newest = inc.calls[inc.calls.length - 1];
  const quiet = isOver(inc, now) && inc.status !== 'cleared';
  const heard = inc.status ? pretty(inc.status) : 'Not heard';
  const units = incidentUnits(inc.aiSummary);
  const timeline = inc.aiSummary?.timeline ?? [];

  return (
    <Box component="section" aria-label="Incident details" sx={{ height: '100%', display: 'flex', flexDirection: 'column', minHeight: 0, bgcolor: surface.surface }}>
      <Box sx={{ display: 'flex', alignItems: 'flex-start', gap: 1, px: 2, py: 1.25, borderBottom: `1px solid ${surface.border}` }}>
        <Box sx={{ flex: 1, minWidth: 0 }}>
          <Typography sx={{ fontSize: 12, fontWeight: 700, color: CALL_GROUPS[groupOf(inc.callType)].color }}>{callTypeLabel(inc.callType)}</Typography>
          <Typography component="h2" sx={{ fontSize: 16, fontWeight: 700, lineHeight: 1.35 }}>
            {inc.headline || inc.location || inc.summary || callTypeLabel(inc.callType)}
          </Typography>
        </Box>
        <Tooltip title="Close (Esc)">
          <IconButton size="small" onClick={onClose} aria-label="Close incident"><CloseIcon fontSize="small" /></IconButton>
        </Tooltip>
      </Box>

      <Box sx={{ flex: 1, minHeight: 0, overflowY: 'auto', px: 2, py: 1.5, fontSize: 13 }}>
        <Box component="dl" sx={{ m: 0, display: 'grid', gridTemplateColumns: '72px minmax(0, 1fr)', rowGap: 0.75, columnGap: 1.5 }}>
          <Field label="Status">
            <Box component="span" sx={{ fontWeight: 700, color: statusColor(quiet ? 'cleared' : inc.status) }}>{quiet ? 'Cleared' : heard}</Box>
            {quiet && <Box component="span" sx={{ color: text.secondary }}> after {QUIET_MS / 60_000} minutes without a call. Last status: {heard.toLowerCase()}.</Box>}
          </Field>
          <Field label="Opened">{clock(inc.calls[0].timestamp)}{inc.calls.length > 1 && ` · last call ${clock(newest.timestamp)}`}</Field>
          {inc.location && <Field label="Location">{inc.location}</Field>}
          {town.town && <Field label="Town">{town.town}{town.guess && <Box component="span" sx={{ color: text.secondary }}>, going by the channel</Box>}</Field>}
          {inc.service && <Field label="Service">{pretty(inc.service)}</Field>}
          {units.length > 0 && (
            <Field label="Units">
              <Box component="ul" sx={{ m: 0, p: 0, listStyle: 'none' }}>{units.map(u => <li key={u}>{u}</li>)}</Box>
            </Field>
          )}
        </Box>
        {inc.summary && (
          <Typography sx={{ fontSize: 14, lineHeight: 1.5, mt: 1.5 }}>
            <TenCodeText text={inc.summary} alphaTag={newest.alphaTag} frequency={newest.frequency} />
          </Typography>
        )}

        {timeline.length > 0 && (
          <>
            <Heading>Timeline</Heading>
            <Box component="ol" sx={{ m: 0, p: 0, listStyle: 'none' }}>
              {timeline.map((e, i) => {
                const call = inc.calls.find(c => c.id === e.callId);
                return (
                  <Box component="li" key={i} sx={{ display: 'grid', gridTemplateColumns: '84px minmax(0, 1fr)', columnGap: 1.5, py: 0.35 }}>
                    <Box component="span" sx={{ fontFamily: typography.mono, fontSize: 12, color: text.secondary }}>{clock(call?.timestamp ?? e.time ?? '')}</Box>
                    <span>{e.unit && <b>{e.unit}: </b>}{e.event}</span>
                  </Box>
                );
              })}
            </Box>
          </>
        )}

        <Heading>Radio calls ({inc.calls.length})</Heading>
        <Box component="ul" ref={listRef} aria-label="Radio calls" sx={{ m: 0, mx: -1, p: 0, listStyle: 'none' }}>
          {inc.calls.map(c => {
            const selected = c.id === callId;
            const playing = c.id === playingId;
            return (
              <Box
                component="li"
                key={c.id}
                aria-current={selected || undefined}
                onClick={() => onSelectCall(c.id)}
                sx={{
                  display: 'flex', gap: 1, px: 1, py: 0.75, borderRadius: '6px', cursor: 'pointer',
                  bgcolor: selected ? alpha(accent.main, 0.12) : 'transparent',
                }}
              >
                <Box sx={{ flex: 1, minWidth: 0 }}>
                  <Box sx={{ color: text.secondary, fontSize: 12 }}>
                    <Box component="span" sx={{ fontFamily: typography.mono }}>{clock(c.timestamp)}</Box>
                    {' · '}{c.alphaTag || `${c.frequency.toFixed(4)} MHz`}
                    {c.detectedTone && (
                      <Box component="span" sx={{ color: status.error, fontWeight: 700 }}> · {c.detectedTone === 'EMRG' ? 'Emergency' : c.detectedTone}</Box>
                    )}
                  </Box>
                  <Box sx={{ overflowWrap: 'anywhere' }}>
                    {c.transcription
                      ? <TenCodeText text={c.transcription} alphaTag={c.alphaTag} frequency={c.frequency} />
                      : <Box component="span" sx={{ color: text.secondary }}>No transcript</Box>}
                  </Box>
                </Box>
                {c.audio_path && (
                  <IconButton
                    size="small"
                    onClick={e => { e.stopPropagation(); onSelectCall(c.id); onPlay(c); }}
                    aria-label={playing ? 'Stop recording' : `Play the call at ${clock(c.timestamp)}`}
                    sx={{ alignSelf: 'flex-start', color: playing ? 'primary.main' : 'text.secondary' }}
                  >
                    {playing ? <StopIcon fontSize="small" /> : <PlayArrowIcon fontSize="small" />}
                  </IconButton>
                )}
              </Box>
            );
          })}
        </Box>
      </Box>
    </Box>
  );
}

export default memo(IncidentDetail);
