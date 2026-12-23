import { render as rtlRender, screen, fireEvent, waitFor } from '@testing-library/react';
import { ThemeProvider } from '@mui/material/styles';
import type { ReactElement } from 'react';
import { describe, it, expect, vi, beforeEach } from 'vitest';
import StatsPage from './StatsPage';
import type { TransmissionStats } from '../lib/stats';
import theme from '../theme/theme';

// The page reads custom tokens (mono font, surface colors) from the app theme.
const render = (ui: ReactElement) => rtlRender(<ThemeProvider theme={theme}>{ui}</ThemeProvider>);

const fetchMock = vi.fn();
vi.stubGlobal('fetch', fetchMock);

const stats = (days: number, over: Partial<TransmissionStats> = {}): TransmissionStats => ({
  days,
  summary: { transmissions: 1200, airtimeSeconds: 7200, longestSeconds: 48, transcribed: 900, toneOuts: 3, activeChannels: 2 },
  channels: [
    { alphaTag: 'County Fire', frequency: 154.43, count: 800, airtimeSeconds: 5000 },
    { alphaTag: '', frequency: 155.0325, count: 400, airtimeSeconds: 2200 },
  ],
  talkgroups: [{ alphaTag: 'County Fire', frequency: 154.43, id: 4021, count: 500, airtimeSeconds: 3000 }],
  sources: [{ alphaTag: 'County Fire', frequency: 154.43, id: 101, count: 90, airtimeSeconds: 600 }],
  tones: [{ name: 'Station 4', count: 3 }],
  ...over,
});

const json = (body: unknown) => ({ ok: true, json: async () => body });

/** Answer each endpoint by URL; `byDays` supplies the stats for a requested window. */
const serve = (byDays: (days: number, params: URLSearchParams) => TransmissionStats | null) => {
  fetchMock.mockImplementation(async (url: string) => {
    if (url.includes('/api/history/stats')) {
      const params = new URL(url, 'http://x').searchParams;
      const body = byDays(Number(params.get('days')), params);
      return body ? json(body) : { ok: false, json: async () => ({}) };
    }
    if (url.includes('/api/history/activity')) return json([{ hour: new Date().toISOString(), count: 5 }]);
    return json([]);
  });
};

describe('StatsPage', () => {
  beforeEach(() => { vi.clearAllMocks(); });

  it('shows headline figures and ranked lists for the default 7-day window', async () => {
    serve(days => stats(days));
    render(<StatsPage />);

    expect(await screen.findByText('1,200')).toBeInTheDocument();     // transmissions
    expect(screen.getByText('2h 00m')).toBeInTheDocument();           // airtime
    expect(screen.getByText('75%')).toBeInTheDocument();              // transcribed
    // Named in the channel list and beside its talkgroup and radio.
    expect(screen.getAllByText('County Fire').length).toBeGreaterThanOrEqual(1);
    // A channel with no name falls back to its frequency.
    expect(screen.getByText('155.0325 MHz')).toBeInTheDocument();
    expect(screen.getByText('Station 4')).toBeInTheDocument();
    expect(fetchMock.mock.calls.some(([u]) => String(u).includes('/api/history/stats?days=7'))).toBe(true);
  });

  it('uses alias names for talkgroups and radios, falling back to the raw ID', async () => {
    serve(days => stats(days));
    const nameFor = vi.fn((kind: string, value: number | null | undefined) => (kind === 'TG' && value === 4021 ? 'Fire Dispatch' : undefined));
    render(<StatsPage nameFor={nameFor} />);

    expect(await screen.findByText('Fire Dispatch')).toBeInTheDocument();
    expect(screen.getByText('101')).toBeInTheDocument();
    expect(nameFor).toHaveBeenCalledWith('TG', 4021, 'County Fire', 154.43);
  });

  it('reloads when the time range changes', async () => {
    serve(days => stats(days, { summary: { ...stats(days).summary, transmissions: days === 1 ? 48 : 1200 } }));
    render(<StatsPage />);
    await screen.findByText('1,200');

    fireEvent.click(screen.getByRole('tab', { name: '24 hours' }));

    expect(await screen.findByText('48')).toBeInTheDocument();
    expect(screen.getByText('2 per hour')).toBeInTheDocument();
    expect(screen.getByText('Transmissions per hour')).toBeInTheDocument();
  });

  it('says so when nothing was recorded', async () => {
    serve(days => stats(days, { summary: { transmissions: 0, airtimeSeconds: 0, longestSeconds: 0, transcribed: 0, toneOuts: 0, activeChannels: 0 }, channels: [], talkgroups: [], sources: [], tones: [] }));
    render(<StatsPage />);

    expect(await screen.findByText('Nothing recorded yet')).toBeInTheDocument();
  });

  it('reports a failed load instead of showing zeros', async () => {
    serve(() => null);
    render(<StatsPage />);

    expect(await screen.findByText(/Could not load statistics/)).toBeInTheDocument();
    expect(screen.queryByText('Transmissions')).not.toBeInTheDocument();
  });


  /** A 7-day window ending now, with every detail field the server adds. */
  const detailed = (days: number): TransmissionStats => {
    const to = new Date();
    const from = new Date(to.getTime() - days * 86_400_000);
    const hourAgo = (h: number) => { const d = new Date(to.getTime() - h * 3_600_000); d.setUTCMinutes(0, 0, 0); return d.toISOString(); };
    return stats(days, {
      from: from.toISOString(), to: to.toISOString(),
      summary: { ...stats(days).summary, emergencies: 2, incidents: 5, activeTalkgroups: 1, activeRadios: 1 },
      previous: { ...stats(days).summary, transmissions: 1000, emergencies: 0 },
      series: [{ hour: hourAgo(1), count: 1200, airtimeSeconds: 7200 }],
      previousSeries: [{ hour: new Date(Date.parse(hourAgo(1)) - days * 86_400_000).toISOString(), count: 1000, airtimeSeconds: 6000 }],
      channelSeries: [
        { alphaTag: 'County Fire', frequency: 154.43, hour: hourAgo(1), count: 800 },
        { alphaTag: '', frequency: 155.0325, hour: hourAgo(1), count: 400 },
      ],
      durations: [
        { minSeconds: 0, maxSeconds: 5, count: 700 }, { minSeconds: 5, maxSeconds: 15, count: 400 },
        { minSeconds: 15, maxSeconds: 30, count: 100 }, { minSeconds: 30, maxSeconds: 60, count: 0 },
        { minSeconds: 60, maxSeconds: 120, count: 0 }, { minSeconds: 120, maxSeconds: null, count: 0 },
      ],
      services: [{ name: 'fire', count: 40 }, { name: 'ems', count: 12 }],
      callTypes: [{ name: 'traffic_collision', count: 3 }],
    });
  };

  it('compares with the previous window and shows the detail charts', async () => {
    serve(days => detailed(days));
    render(<StatsPage />);

    expect(await screen.findByText('Transmissions per day')).toBeInTheDocument();
    expect(screen.getAllByText('1,200').length).toBeGreaterThan(0);
    expect(fetchMock.mock.calls.some(([u]) => String(u).includes('detail=true'))).toBe(true);
    // 1,200 against 1,000 the week before.
    expect(screen.getByLabelText('Up 20% from the 7 days before')).toBeInTheDocument();
    expect(screen.getByText('Emergencies')).toBeInTheDocument();
    expect(screen.getByText('1 talkgroup · 1 radio')).toBeInTheDocument();
    // The per-channel chart has a legend naming each channel and the rest.
    expect(screen.getByText('Busiest channels per day')).toBeInTheDocument();
    expect(screen.getByText('Other channels')).toBeInTheDocument();
    expect(screen.getByText('Transmission length')).toBeInTheDocument();
    expect(screen.getByText('Under 5s')).toBeInTheDocument();
    expect(screen.getByText('Collision')).toBeInTheDocument();
    expect(screen.getByText('EMS')).toBeInTheDocument();
  });

  it('switches the time chart to airtime and to a table', async () => {
    serve(days => detailed(days));
    render(<StatsPage />);
    await screen.findByText('Transmissions per day');

    fireEvent.click(screen.getByRole('tab', { name: 'Airtime' }));
    expect(screen.getByText('Airtime per day')).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Show airtime per day as a table' }));
    expect(screen.getByRole('table', { name: 'Transmissions and airtime per day' })).toBeInTheDocument();
  });

  it('opens the calls for a channel or talkgroup in the selected range', async () => {
    serve(days => detailed(days));
    const onOpenCalls = vi.fn();
    render(<StatsPage onOpenCalls={onOpenCalls} />);
    await screen.findByText('Transmissions per day');

    fireEvent.click(screen.getByRole('button', { name: /^Show calls: County Fire · 154.43 MHz/ }));
    expect(onOpenCalls).toHaveBeenLastCalledWith(expect.objectContaining({
      label: 'County Fire · the last 7 days', channel: 'County Fire', frequency: 154.43,
      since: expect.any(String), until: expect.any(String),
    }));

    fireEvent.click(screen.getByRole('button', { name: /^Show calls: 4021 · County Fire/ }));
    expect(onOpenCalls).toHaveBeenLastCalledWith(expect.objectContaining({ talkgroup: 4021, frequency: 154.43 }));
    expect(onOpenCalls.mock.lastCall![0].source).toBeUndefined();
  });

  it('asks for a custom range of whole days', async () => {
    serve((days, params) => (params.get('from') ? detailed(3) : stats(days)));
    render(<StatsPage />);
    await screen.findByText('Transmissions per day');

    fireEvent.click(screen.getByRole('tab', { name: 'Custom' }));
    fireEvent.change(screen.getByLabelText('From'), { target: { value: '2026-03-01' } });
    fireEvent.change(screen.getByLabelText('To'), { target: { value: '2026-03-03' } });

    const asked = (from: Date, to: Date) => fetchMock.mock.calls
      .map(([u]) => new URL(String(u), 'http://x').searchParams)
      .some(p => p.get('from') === from.toISOString() && p.get('to') === to.toISOString());
    await waitFor(() => expect(asked(new Date(2026, 2, 1), new Date(2026, 2, 4))).toBe(true));

    // An impossible range is explained rather than requested.
    fireEvent.change(screen.getByLabelText('To'), { target: { value: '2026-02-01' } });
    expect(screen.getByRole('alert')).toHaveTextContent('The end date is before the start date.');
  });
});
