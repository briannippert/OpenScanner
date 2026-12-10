import { beforeEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import CommandPalette from './CommandPalette';
import { ThemeProvider } from '@mui/material/styles';
import theme from '../../theme/theme';

const fetchMock = vi.fn();
vi.stubGlobal('fetch', fetchMock);

const actions = {
  onClose: vi.fn(), onHold: vi.fn(), onResume: vi.fn(), onSkip: vi.fn(),
  onOpenSettings: vi.fn(), onOpenFireTones: vi.fn(), onOpenChannels: vi.fn(),
  onOpenAliases: vi.fn(), onOpenStats: vi.fn(), onOpenSystemDebug: vi.fn(),
  onOpenUpdate: vi.fn(), onToggleFullscreen: vi.fn(), onOpenLiveOps: vi.fn(),
  onOpenTransmission: vi.fn(),
};

describe('CommandPalette transcript search', () => {
  beforeEach(() => { vi.clearAllMocks(); });

  it('searches recordings and opens a matching transcript in Live Ops', async () => {
    fetchMock.mockResolvedValue({ ok: true, json: async () => ({ items: [{
      id: 'recording-1', timestamp: '2026-12-09T12:00:00Z', frequency: 154.43,
      alphaTag: 'County Fire', description: 'Dispatch', transcription: 'Engine four responding to Main Street',
    }] }) });
    render(<ThemeProvider theme={theme}><CommandPalette open channels={[]} {...actions} /></ThemeProvider>);

    fireEvent.change(screen.getByPlaceholderText('Search transcripts, channels, or commands…'), { target: { value: 'Main Street' } });
    await waitFor(() => expect(fetchMock).toHaveBeenCalledWith('/api/transmissions?q=Main%20Street&limit=8', expect.anything()));
    fireEvent.click(await screen.findByText(/Engine four responding to Main Street/));

    expect(actions.onOpenTransmission).toHaveBeenCalledWith('recording-1');
    expect(actions.onClose).toHaveBeenCalledOnce();
  });
});
