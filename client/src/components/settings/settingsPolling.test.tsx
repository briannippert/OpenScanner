import { act, render, screen } from '@testing-library/react';
import { ThemeProvider } from '@mui/material/styles';
import { afterEach, expect, it, vi } from 'vitest';
import SettingsManager from './SettingsManager';
import theme from '../../theme/theme';

afterEach(() => { vi.useRealTimers(); vi.unstubAllGlobals(); });

it('keeps the page on screen while it polls for a model download', async () => {
  vi.useFakeTimers();
  const settings = { EnableTranscription: 'true', TranscriptionModel: 'small.en', TranscriptionModelStatus: 'downloading:small.en', TranscriptionThreads: '3' };
  let polls = 0;
  let hang = false;
  vi.stubGlobal('fetch', vi.fn((url: string) => {
    if (url.endsWith('/api/settings')) {
      polls++;
      if (hang) return new Promise(() => {}); // a poll still under way
      return Promise.resolve({ ok: true, json: async () => settings });
    }
    return Promise.resolve({ ok: true, json: async () => ({}) });
  }));
  render(<ThemeProvider theme={theme}><SettingsManager open onClose={() => {}} section="transcription" /></ThemeProvider>);
  await act(async () => { await vi.advanceTimersByTimeAsync(100); });
  const threads = screen.getByDisplayValue('3');
  threads.focus();
  const before = polls;
  hang = true;
  await act(async () => { await vi.advanceTimersByTimeAsync(3500); });
  expect(polls).toBeGreaterThan(before);
  expect(threads).toBeInTheDocument();
  expect(threads).toHaveFocus();
});
