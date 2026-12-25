import { act, fireEvent, render, screen } from '@testing-library/react';
import { beforeEach, expect, it, vi } from 'vitest';
import MapPage from './MapPage';
import type { MapIncident } from '../lib/callTypes';

const audio = vi.hoisted(() => ({ use: vi.fn(), play: vi.fn(), stop: vi.fn() }));
vi.mock('../hooks/useAudioPipeline', () => ({
  useAudioPipeline: (volume: number) => {
    audio.use(volume);
    return { playingId: null, nowPlaying: null, playRawAudio: audio.play, stop: audio.stop };
  },
}));
vi.mock('../hooks/useLiveLogs', () => ({ useLiveLogs: () => true }));
vi.mock('../hooks/useRadioData', () => ({ useRadioData: () => ({ rows: [] }), latestPositions: () => [] }));
vi.mock('../components/map/CallMap', () => ({
  default: ({ onPlay }: { onPlay: (i: MapIncident) => void }) => (
    <button onClick={() => onPlay({ calls: [{ id: 'c1', audio_path: 'c1.wav', frequency: 155 }] } as MapIncident)}>popup play</button>
  ),
}));

beforeEach(() => {
  localStorage.clear();
  audio.use.mockClear();
  audio.play.mockClear();
  vi.stubGlobal('fetch', vi.fn(async () => new Response('[]')));
});

it('plays a recording aloud while the header is muted, and leaves the header muted', async () => {
  localStorage.setItem('scannerVolume', '0');
  localStorage.setItem('scannerVolumeBeforeMute', '0.4');
  await act(async () => { render(<MapPage embedded />); });
  fireEvent.click(screen.getByText('popup play'));
  expect(audio.play).toHaveBeenCalledWith('c1', 'c1.wav', undefined, expect.any(String));
  expect(audio.use).toHaveBeenLastCalledWith(0.4);
  expect(localStorage.getItem('scannerVolume')).toBe('0');
});

it('plays at the level the header has now, not when the map opened', async () => {
  localStorage.setItem('scannerVolume', '0.8');
  await act(async () => { render(<MapPage embedded />); });
  localStorage.setItem('scannerVolume', '0.2');
  fireEvent.click(screen.getByText('popup play'));
  expect(audio.use).toHaveBeenLastCalledWith(0.2);
});
