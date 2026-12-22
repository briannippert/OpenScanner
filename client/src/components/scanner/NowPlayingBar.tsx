import React, { memo, useCallback, useEffect, useRef, useState } from 'react';
import { Box, Typography, IconButton, Tooltip, Button } from '@mui/material';
import { useTheme, alpha } from '@mui/material/styles';
import PlayArrowIcon from '@mui/icons-material/PlayArrow';
import PauseIcon from '@mui/icons-material/Pause';
import SkipNextIcon from '@mui/icons-material/SkipNext';
import SkipPreviousIcon from '@mui/icons-material/SkipPrevious';
import CloseIcon from '@mui/icons-material/Close';
import DownloadIcon from '@mui/icons-material/Download';
import GraphicEqIcon from '@mui/icons-material/GraphicEq';
import type { NowPlaying } from '../../hooks/useAudioPipeline';

interface Props {
  nowPlaying: NowPlaying;
  isPaused: boolean;
  /** Polled every animation frame; position lives outside React state (see useAudioPipeline). */
  getPosition: () => number;
  playbackRate: number;
  onTogglePause: () => void;
  onSeek: (sec: number) => void;
  onSetRate: (rate: number) => void;
  onStop: () => void;
  /** Shown only where there is a list to move through. */
  onNext?: () => void;
  onPrevious?: () => void;
  /** Later calls play by themselves after this one; `remaining` says how many. */
  playingAll?: boolean;
  remaining?: number;
}

const RATES = [1, 1.25, 1.5, 2, 0.5, 0.75];

const fmt = (s: number) => {
  if (!isFinite(s) || s < 0) s = 0;
  const m = Math.floor(s / 60);
  const sec = Math.floor(s % 60);
  return `${m}:${sec.toString().padStart(2, '0')}`;
};

/** Seconds moved per arrow-key press on the scrubber. */
const KEY_SEEK_SEC = 5;

const Waveform: React.FC<{ peaks: number[]; progress: number; duration: number; color: string; onSeek: (fraction: number) => void }> = ({ peaks, progress, duration, color, onSeek }) => {
  const canvasRef = useRef<HTMLCanvasElement>(null);
  const theme = useTheme();
  const draggingRef = useRef(false);

  useEffect(() => {
    const canvas = canvasRef.current;
    if (!canvas) return;
    const ctx = canvas.getContext('2d');
    if (!ctx) return;
    const dpr = window.devicePixelRatio || 1;
    const w = canvas.clientWidth;
    const h = canvas.clientHeight;
    if (canvas.width !== w * dpr || canvas.height !== h * dpr) {
      canvas.width = w * dpr;
      canvas.height = h * dpr;
    }
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    ctx.clearRect(0, 0, w, h);

    const n = peaks.length;
    if (n === 0) return;
    const barW = w / n;
    const gap = Math.min(1, barW * 0.35);
    const mid = h / 2;
    const played = progress * w;
    const mutedColor = theme.palette.surface.borderStrong;

    for (let i = 0; i < n; i++) {
      const x = i * barW;
      const barH = Math.max(2, peaks[i] * (h - 2));
      ctx.fillStyle = x < played ? color : mutedColor;
      ctx.fillRect(x + gap / 2, mid - barH / 2, Math.max(1, barW - gap), barH);
    }
  }, [peaks, progress, color, theme]);

  const seekFromEvent = (clientX: number) => {
    const canvas = canvasRef.current;
    if (!canvas) return;
    const rect = canvas.getBoundingClientRect();
    onSeek(Math.max(0, Math.min(1, (clientX - rect.left) / rect.width)));
  };

  // Keyboard control, matching what role="slider" promises to assistive tech.
  const onKeyDown = (e: React.KeyboardEvent) => {
    const step = duration > 0 ? KEY_SEEK_SEC / duration : 0.05;
    let next: number;
    switch (e.key) {
      case 'ArrowLeft': case 'ArrowDown': next = progress - step; break;
      case 'ArrowRight': case 'ArrowUp': next = progress + step; break;
      case 'Home': next = 0; break;
      case 'End': next = 1; break;
      default: return;
    }
    e.preventDefault();
    onSeek(Math.max(0, Math.min(1, next)));
  };

  return (
    <canvas
      ref={canvasRef}
      role="slider"
      tabIndex={0}
      aria-label="Seek"
      aria-valuemin={0}
      aria-valuemax={100}
      aria-valuenow={Math.round(progress * 100)}
      aria-valuetext={`${fmt(progress * duration)} of ${fmt(duration)}`}
      onKeyDown={onKeyDown}
      style={{ width: '100%', height: 36, display: 'block', cursor: 'pointer', touchAction: 'none' }}
      onPointerDown={(e) => { draggingRef.current = true; e.currentTarget.setPointerCapture(e.pointerId); seekFromEvent(e.clientX); }}
      onPointerMove={(e) => { if (draggingRef.current) seekFromEvent(e.clientX); }}
      onPointerUp={(e) => { draggingRef.current = false; e.currentTarget.releasePointerCapture(e.pointerId); }}
    />
  );
};

const NowPlayingBar: React.FC<Props> = ({ nowPlaying, isPaused, getPosition, playbackRate, onTogglePause, onSeek, onSetRate, onStop, onNext, onPrevious, playingAll = false, remaining = 0 }) => {
  const theme = useTheme();
  const accent = theme.palette.primary.main;

  // The bar owns the per-frame position updates so only it re-renders while a clip plays.
  // Setting an unchanged value is a no-op, so a paused bar costs one cheap read per frame.
  const [positionSec, setPositionSec] = useState(0);
  useEffect(() => {
    let raf = requestAnimationFrame(function tick() {
      setPositionSec(getPosition());
      raf = requestAnimationFrame(tick);
    });
    return () => cancelAnimationFrame(raf);
  }, [getPosition]);

  const duration = nowPlaying.duration;
  const seekFraction = useCallback((f: number) => onSeek(f * duration), [onSeek, duration]);
  const progress = nowPlaying.duration > 0 ? positionSec / nowPlaying.duration : 0;

  const cycleRate = () => {
    const idx = RATES.indexOf(playbackRate);
    onSetRate(RATES[(idx + 1) % RATES.length] ?? 1);
  };

  return (
    <Box
      sx={{
        flexShrink: 0,
        display: 'flex',
        alignItems: 'center',
        // On a phone the seek bar gets a line of its own.
        flexWrap: { xs: 'wrap', sm: 'nowrap' },
        gap: { xs: 1, sm: 2 },
        px: { xs: 1, sm: 2 },
        py: 1,
        borderTop: '1px solid',
        borderColor: 'surface.border',
        bgcolor: 'surface.raised',
        animation: 'rowEnter 200ms ease',
      }}
    >
      <GraphicEqIcon sx={{ color: 'primary.main', flexShrink: 0, display: { xs: 'none', sm: 'block' } }} />
      <Box sx={{ minWidth: { xs: 90, sm: 140 }, maxWidth: 200, flexGrow: { xs: 1, sm: 0 }, flexShrink: 0 }}>
        <Typography variant="body2" fontWeight={700} noWrap>{nowPlaying.label || 'Recording'}</Typography>
        <Typography variant="caption" color="text.secondary" noWrap sx={{ fontFamily: (t) => t.typography.mono.fontFamily }}>
          {fmt(positionSec)} / {fmt(nowPlaying.duration)}{playingAll && ` · ${remaining} left`}
        </Typography>
      </Box>

      {onPrevious && <Tooltip title="Previous call (P)">
        <IconButton onClick={onPrevious} sx={{ color: 'text.secondary', flexShrink: 0, display: { xs: 'none', sm: 'inline-flex' } }} aria-label="Previous call">
          <SkipPreviousIcon />
        </IconButton>
      </Tooltip>}
      <Tooltip title={`${isPaused ? 'Play' : 'Pause'}${onNext ? ' (K)' : ''}`}>
        <IconButton onClick={onTogglePause} sx={{ color: 'primary.main', flexShrink: 0 }} aria-label={isPaused ? 'Play' : 'Pause'}>
          {isPaused ? <PlayArrowIcon /> : <PauseIcon />}
        </IconButton>
      </Tooltip>
      {onNext && <Tooltip title="Next call (N)">
        <IconButton onClick={onNext} sx={{ color: 'text.secondary', flexShrink: 0 }} aria-label="Next call">
          <SkipNextIcon />
        </IconButton>
      </Tooltip>}

      <Box sx={{ flexGrow: 1, minWidth: 0, flexBasis: { xs: '100%', sm: 0 }, order: { xs: -1, sm: 0 } }}>
        <Waveform peaks={nowPlaying.peaks} progress={progress} duration={duration} color={accent} onSeek={seekFraction} />
      </Box>

      <Tooltip title="Playback speed">
        <Button
          size="small"
          variant="outlined"
          color="inherit"
          onClick={cycleRate}
          sx={{ minWidth: 48, flexShrink: 0, fontFamily: (t) => t.typography.mono.fontFamily, borderColor: alpha(accent, 0.4) }}
        >
          {playbackRate}×
        </Button>
      </Tooltip>
      <Tooltip title="Download">
        <IconButton
          component="a"
          href={`/audio/${nowPlaying.filename}`}
          download={nowPlaying.filename.split('/').pop() || 'recording.wav'}
          sx={{ color: 'text.secondary', flexShrink: 0, display: { xs: 'none', sm: 'inline-flex' } }}
          aria-label="Download recording"
        >
          <DownloadIcon />
        </IconButton>
      </Tooltip>
      <Tooltip title="Close">
        <IconButton onClick={onStop} sx={{ color: 'text.secondary', flexShrink: 0 }} aria-label="Stop playback">
          <CloseIcon />
        </IconButton>
      </Tooltip>
    </Box>
  );
};

export default memo(NowPlayingBar);
