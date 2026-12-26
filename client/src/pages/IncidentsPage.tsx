/** The incident board as a page of its own (/incidents), with its own player. */
import { useCallback, useEffect, useState } from 'react';
import { Box } from '@mui/material';
import IncidentsPanel from '../components/incidents/IncidentsPanel';
import NowPlayingBar from '../components/scanner/NowPlayingBar';
import { useAudioPipeline } from '../hooks/useAudioPipeline';
import { incidentCallLabel } from '../lib/incidentBoard';
import { unmutedVolume } from '../lib/volume';
import type { Channel, IncidentCall } from '../types';

interface Props {
  channels: Channel[];
  /** Calls that set off a fire tone-out alert. */
  toneOutIds: ReadonlySet<string>;
}

export default function IncidentsPage({ channels, toneOutIds }: Props) {
  // Muting the header silences live audio, not a recording someone chose to play here.
  const [volume, setVolume] = useState(unmutedVolume);
  const audio = useAudioPipeline(volume, { live: false });
  const { stop: stopAudio, playRawAudio } = audio;
  useEffect(() => () => stopAudio(), [stopAudio]);
  useEffect(() => { document.title = 'Incidents · OpenScanner'; }, []);

  const play = useCallback((call: IncidentCall) => {
    if (!call.audio_path) return;
    setVolume(unmutedVolume());
    void playRawAudio(call.id, call.audio_path, call.duration ?? undefined, incidentCallLabel(call));
  }, [playRawAudio]);

  return (
    <Box sx={{ height: '100%', minHeight: 0, width: '100%', display: 'flex', flexDirection: 'column' }}>
      <IncidentsPanel channels={channels} toneOutIds={toneOutIds} playingId={audio.playingId} onPlay={play} />
      {audio.nowPlaying && (
        <NowPlayingBar
          nowPlaying={audio.nowPlaying}
          isPaused={audio.isPaused}
          getPosition={audio.getPosition}
          playbackRate={audio.playbackRate}
          onTogglePause={audio.togglePause}
          onSeek={audio.seek}
          onSetRate={audio.setRate}
          onStop={audio.stop}
        />
      )}
    </Box>
  );
}
