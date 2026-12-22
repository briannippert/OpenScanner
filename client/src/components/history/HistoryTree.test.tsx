import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { ThemeProvider } from '@mui/material/styles';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import theme from '../../theme/theme';
import { YearNode } from './HistoryTree';

const requests: string[] = [];
let failMonths: boolean;
let dailyLog: boolean;
beforeEach(() => {
  requests.length = 0;
  failMonths = false;
  dailyLog = true;
  vi.spyOn(console, 'error').mockImplementation(() => {});
  vi.stubGlobal('fetch', vi.fn(async (url: string) => {
    requests.push(url);
    if (url.endsWith('/months') && failMonths) return new Response('', { status: 500 });
    const body = url.endsWith('/months') ? ['03']
      : url.endsWith('/days') ? ['09']
      : url.endsWith('/channels') ? [{ frequency: 154.43, alphaTag: 'Fire & EMS' }]
      : url.includes('/powerdms/check/') ? { exists: dailyLog }
      : [{ id: 'c1', timestamp: '2026-03-09T12:00:00Z', frequency: 154.43, alphaTag: 'Fire & EMS', transcription: 'Engine four responding', audio_path: 'c1.wav', duration: 3 }];
    return new Response(JSON.stringify(body));
  }));
});
afterEach(() => { vi.unstubAllGlobals(); vi.restoreAllMocks(); });

const onDelete = vi.fn();
const show = (dept: string | null = null) => render(
  <ThemeProvider theme={theme}><YearNode year="2026" powerDmsDept={dept} playingId={null} onPlay={vi.fn()} onDelete={onDelete} onFavoriteToggle={vi.fn()} /></ThemeProvider>);
const open = async (name: string | RegExp) => fireEvent.click(await screen.findByText(name));

it('loads each level when it is opened, down to the calls, and only once', async () => {
  show();
  expect(requests).toEqual([]);
  await open('2026');
  await open('Mar');
  await open('Day 09');
  await open('Fire & EMS');
  expect(await screen.findByText(/Engine four responding/)).toBeInTheDocument();
  expect(requests).toEqual([
    '/api/history/2026/months', '/api/history/2026/03/days', '/api/history/2026/03/09/channels',
    '/api/history/filter?year=2026&month=03&day=09&alphaTag=Fire%20%26%20EMS&frequency=154.43',
  ]);
  fireEvent.click(screen.getByRole('button', { name: 'Delete recording' }));
  await waitFor(() => expect(screen.queryByText(/Engine four responding/)).not.toBeInTheDocument());
  expect(onDelete).toHaveBeenCalledWith('c1');
  expect(screen.getByText('Nothing here.')).toBeInTheDocument();

  await open('2026'); // close and open again
  await open('2026');
  expect(requests).toHaveLength(4);
});

it('offers a retry when a level cannot be loaded', async () => {
  failMonths = true;
  show();
  await open('2026');
  await screen.findByText("Couldn't load this.");
  failMonths = false;
  fireEvent.click(screen.getByRole('button', { name: 'Retry' }));
  expect(await screen.findByText('Mar')).toBeInTheDocument();
});

it('links a day to its PowerDMS log, when there is one', async () => {
  const openWindow = vi.spyOn(window, 'open').mockReturnValue(null);
  const { unmount } = show('mytown-pd');
  await open('2026');
  await open('Mar');
  fireEvent.click(await screen.findByRole('button', { name: 'Open PowerDMS daily log' }));
  expect(openWindow).toHaveBeenCalledWith('/api/powerdms/daily-log/2026/03/09', '_blank');
  expect(requests.some(r => r.endsWith('/channels'))).toBe(false); // the day itself stays closed
  unmount();

  dailyLog = false;
  show('mytown-pd');
  await open('2026');
  await open('Mar');
  expect(await screen.findByRole('button', { name: 'Open PowerDMS daily log' })).toBeDisabled();
});
