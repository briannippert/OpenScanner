import { render, screen, fireEvent, within, waitFor } from '@testing-library/react';
import { describe, it, expect, vi, beforeEach } from 'vitest';
import ReportPage from './ReportPage';
import type { MapCall } from '../types';

vi.mock('../hooks/useAudioPipeline', () => ({
  useAudioPipeline: () => ({ playingId: null, nowPlaying: null, playRawAudio: vi.fn(), stop: vi.fn() }),
}));

const fetchMock = vi.fn();
vi.stubGlobal('fetch', fetchMock);

const at = (h: number, m: number) => new Date(2026, 11, 3, h, m).toISOString();
const base = { frequency: 154.43, audio_path: 'x.wav', duration: 5, lat: 0, lon: 0 };

const calls: MapCall[] = [
  { ...base, id: 'f1', timestamp: at(9, 30), alphaTag: 'County Fire', callType: 'fire', service: 'fire', incidentId: 'fire',
    transcription: 'Station 3, structure fire, 42 Orchard Lane.', summary: 'Structure fire', address: '42 Orchard Ln',
    incidentSummary: {
      incidentId: 'fire', headline: 'Working structure fire', summary: 'Knocked down in 22 minutes.', callType: 'fire', status: 'under_control',
      units: ['Engine 31', 'Ladder 3'], timeline: [
        { callId: 'f1', unit: 'Dispatch', event: 'Station 3 toned out' },
        { callId: 'f2', unit: 'Engine 31', event: 'On scene, establishing command' },
      ], omitted: 0, callCount: 2, updatedAt: at(10, 0),
    } },
  { ...base, id: 'f2', timestamp: at(9, 36), alphaTag: 'County Fire', callType: 'fire', service: 'fire', incidentId: 'fire',
    transcription: 'Engine 31 on scene.', summary: 'On scene' },
  { ...base, id: 'p1', timestamp: at(21, 30), alphaTag: 'County PD', callType: 'traffic_stop', service: 'police', incidentId: 'p1',
    transcription: 'Unit 221, traffic stop Route 9.' },
];

describe('ReportPage', () => {
  beforeEach(() => {
    fetchMock.mockReset();
    window.history.replaceState(null, '', '/report?date=2026-12-03');
    fetchMock.mockImplementation(async (url: string) => ({
      ok: true,
      json: async () => (url.includes('/api/ai/capabilities') ? { supported: true, enabled: true } : calls),
    }));
  });

  it("asks for the chosen day's incidents and shows the totals", async () => {
    render(<ReportPage />);
    expect(await screen.findByText('Working structure fire')).toBeInTheDocument();

    const url = fetchMock.mock.calls.map(c => String(c[0])).find(u => u.includes('/api/ai/incidents'))!;
    const q = new URL(url, 'http://x').searchParams;
    expect(new Date(q.get('since')!).getTime()).toBe(new Date(2026, 11, 3).getTime());
    expect(new Date(q.get('until')!).getTime()).toBe(new Date(2026, 11, 4).getTime());

    expect(screen.getByText('2 incidents from 3 analysed calls')).toBeInTheDocument();
    expect(screen.getAllByTestId('report-incident')).toHaveLength(2);
  });

  it('shows the AI summary and follow-ups, with the original messages folded', async () => {
    render(<ReportPage />);
    const fire = (await screen.findAllByTestId('report-incident')).find(e => within(e).queryByText('Working structure fire'))!;

    expect(within(fire).getByText('Knocked down in 22 minutes.')).toBeInTheDocument();
    expect(within(fire).getByText('Engine 31', { selector: 'span' })).toBeInTheDocument();
    expect(within(fire).getByText('On scene, establishing command')).toBeInTheDocument();
    expect(within(fire).queryByText('Engine 31 on scene.')).not.toBeInTheDocument();

    fireEvent.click(within(fire).getByRole('button', { name: /Show original messages/ }));
    expect(within(fire).getByText('Engine 31 on scene.')).toBeInTheDocument();
  });

  it('shows the message itself when there is no AI summary', async () => {
    render(<ReportPage />);
    const stop = (await screen.findAllByTestId('report-incident')).find(e => within(e).queryByText(/Route 9\./))!;
    expect(within(stop).queryByRole('button', { name: /original message/ })).not.toBeInTheDocument();
  });

  it('filters by call group and by search', async () => {
    render(<ReportPage />);
    await screen.findByText('Working structure fire');

    fireEvent.click(screen.getByRole('button', { name: /Police & traffic/ }));
    await waitFor(() => expect(screen.getAllByTestId('report-incident')).toHaveLength(1));
    expect(screen.queryByText('Working structure fire')).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: /Police & traffic/ }));
    fireEvent.change(screen.getByPlaceholderText(/Search incidents/), { target: { value: 'ladder 3' } });
    await waitFor(() => expect(screen.getAllByTestId('report-incident')).toHaveLength(1));
    expect(screen.getByText('Working structure fire')).toBeInTheDocument();
  });
});
