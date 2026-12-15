import { render as rtlRender, screen, fireEvent, within, waitFor } from '@testing-library/react';
import { ThemeProvider } from '@mui/material/styles';
import type { ReactElement } from 'react';
import { describe, it, expect, vi, beforeEach } from 'vitest';
import ChannelManager from './ChannelManager';
import theme from '../../theme/theme';
import type { Channel, RadiosResponse } from '../../types';

const fetchMock = vi.fn();
vi.stubGlobal('fetch', fetchMock);

const render = (ui: ReactElement) => rtlRender(<ThemeProvider theme={theme}>{ui}</ThemeProvider>);

const ch = (id: number, frequency: number, alphaTag: string): Channel => ({
  id, frequency, alphaTag, description: '', license: '', type: 'RM', tone: '', mode: 'NFM', tag: '', avoid: false,
});

const channels = [ch(1, 155.0, 'Fire'), ch(2, 460.0, 'Police')];

const radios = (mode: 'auto' | 'manual'): RadiosResponse => ({
  mode,
  devices: ['A', 'B'].map((x, i) => ({
    id: `sn:${x}`, label: `SDR ${x}`, serial: x, product: 'RTL', attached: true, index: i, serialIsUnique: true,
    enabled: true, ppm: 0, gainAnalog: 0, gainDigital: 0, gainMixed: 0, role: 'FastScan' as const,
  })),
  plan: {
    totalChannels: 2, fastScanned: 2, scanned: 2,
    devices: [
      { deviceId: 'sn:A', label: 'SDR A', role: 'FastScan', gainClass: 'Analog', gain: 0, spanMHz: 0, frequencies: [155.0], channelIds: [1] },
      { deviceId: 'sn:B', label: 'SDR B', role: 'FastScan', gainClass: 'Analog', gain: 0, spanMHz: 0, frequencies: [460.0], channelIds: [2] },
    ],
    autoPlacedChannelIds: mode === 'manual' ? [2] : [],
    unscannedChannelIds: [],
  },
  warnings: [],
});

const respond = (body: unknown) => ({ ok: true, status: 200, json: async () => body, text: async () => '' });

const renderManager = () =>
  render(<ChannelManager open onClose={() => {}} channels={channels} onSave={() => {}} onDelete={() => {}} />);

describe('ChannelManager SDR placement', () => {
  beforeEach(() => vi.clearAllMocks());

  it('shows where Auto mode put each channel', async () => {
    fetchMock.mockResolvedValue(respond(radios('auto')));
    renderManager();

    expect(await screen.findByText('SDR A · fast')).toBeInTheDocument();
    expect(screen.getByText('SDR B · fast')).toBeInTheDocument();
    expect(screen.queryByRole('combobox', { name: /SDR for/ })).not.toBeInTheDocument();
  });

  it('pins a channel in Manual mode', async () => {
    fetchMock.mockResolvedValue(respond(radios('manual')));
    renderManager();

    const picker = await screen.findByRole('combobox', { name: 'SDR for Fire' });
    // Police was left on Auto and the planner placed it.
    expect(screen.getByText('AUTO → SDR B')).toBeInTheDocument();

    fireEvent.mouseDown(picker);
    fireEvent.click(within(screen.getByRole('listbox')).getByText('SDR B'));

    await waitFor(() => {
      const call = fetchMock.mock.calls.find(([url, init]) =>
        String(url).endsWith('/api/radios/assignments') && init?.method === 'PUT');
      expect(call).toBeDefined();
      expect(JSON.parse(call![1].body)).toEqual({ channelIds: [1], deviceId: 'sn:B' });
    });
  });

  it('hides the column with a single dongle', async () => {
    const one = radios('manual');
    one.devices = one.devices.slice(0, 1);
    fetchMock.mockResolvedValue(respond(one));
    renderManager();

    await screen.findByText('Fire');
    await waitFor(() => expect(fetchMock).toHaveBeenCalled());
    expect(screen.queryByRole('combobox', { name: /SDR for/ })).not.toBeInTheDocument();
  });
});

describe('ChannelManager with a radio and an SDR', () => {
  beforeEach(() => { vi.clearAllMocks(); fetchMock.mockResolvedValue(respond(radios('auto'))); });

  const mixed: Channel[] = [{ ...channels[0], receiver: 'DM1701' }, { ...channels[1], receiver: 'SDR' }];
  const open = (hasSdr = true) => {
    const onSave = vi.fn();
    render(<ChannelManager open onClose={() => {}} channels={mixed} onSave={onSave} onDelete={() => {}} fromRadio="DM-1701" hasSdr={hasSdr} />);
    return onSave;
  };
  const choose = (name: string) => {
    fireEvent.mouseDown(screen.getByRole('combobox', { name: 'Listen with' }));
    fireEvent.click(screen.getByRole('option', { name }));
  };

  it('moves a channel to the SDR', () => {
    const onSave = open();
    fireEvent.click(screen.getByRole('button', { name: 'Edit Fire' }));
    choose('RTL-SDR');
    expect(screen.getByText(/Nothing stored on the radio changes/)).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(onSave).toHaveBeenCalledWith(expect.objectContaining({ id: 1, receiver: 'SDR' }));
  });

  it('says what giving a channel to the radio does', () => {
    open();
    fireEvent.click(screen.getByRole('button', { name: 'Edit Police' }));
    expect(screen.queryByText(/receive only/)).not.toBeInTheDocument();
    choose('DM-1701');
    expect(screen.getByText(/Otherwise it is added there, receive only/)).toBeInTheDocument();
  });

  it('adds channels to the SDR, unless told otherwise', () => {
    open();
    fireEvent.click(screen.getByRole('button', { name: 'Add Channel' }));
    expect(screen.getByRole('combobox', { name: 'P25 demodulation' })).toHaveTextContent('Auto (default)');
    expect(screen.getByRole('combobox', { name: 'Listen with' })).toHaveTextContent('RTL-SDR');
  });

  it('offers no choice with only the radio', () => {
    open(false);
    fireEvent.click(screen.getByRole('button', { name: 'Edit Fire' }));
    expect(screen.queryByRole('combobox', { name: 'Listen with' })).not.toBeInTheDocument();
  });
});

it('saves the narrow filter and simulcast demodulator independently on SDR P25', async () => {
  fetchMock.mockReset().mockImplementation(async (url: string) =>
    respond(url === '/api/scan-groups' ? [] : radios('auto')));
  const onSave = vi.fn();
  const channel = { ...channels[0], mode: 'P25' };
  render(<ChannelManager open onClose={() => {}} channels={[channel]} onSave={onSave} onDelete={() => {}} />);
  fireEvent.click(await screen.findByRole('button', { name: 'Edit Fire' }));
  expect(screen.getByRole('combobox', { name: 'P25 demodulation' })).toHaveTextContent('C4FM');
  const filter = screen.getByRole('combobox', { name: 'P25 filter' });
  expect(filter).toHaveTextContent('Standard');
  fireEvent.mouseDown(filter);
  fireEvent.click(screen.getByRole('option', { name: /Narrow/ }));
  expect(screen.getByRole('combobox', { name: 'P25 demodulation' })).toHaveTextContent('C4FM');
  fireEvent.mouseDown(screen.getByRole('combobox', { name: 'P25 demodulation' }));
  fireEvent.click(screen.getByRole('option', { name: /Simulcast/ }));
  fireEvent.click(screen.getByRole('button', { name: 'Save' }));
  expect(onSave).toHaveBeenCalledWith(expect.objectContaining({ id: 1, bandwidth: 'p25-narrow', p25Demodulation: 'lsm' }));
});

describe('channel groups and priority', () => {
  const group = { id: 3, name: 'Dispatch', avoid: false };
  beforeEach(() => {
    fetchMock.mockReset().mockImplementation(async (url: string) =>
      respond(url === '/api/scan-groups' ? [group] : radios('auto')));
  });

  it('saves group membership and priority together', async () => {
    const onSave = vi.fn();
    render(<ChannelManager open onClose={() => {}} channels={channels} onSave={onSave} onDelete={() => {}} />);
    await screen.findByDisplayValue('Dispatch');
    fireEvent.click(screen.getByRole('button', { name: 'Edit Fire' }));
    fireEvent.mouseDown(screen.getByRole('combobox', { name: 'Scan group' }));
    fireEvent.click(screen.getByRole('option', { name: 'Dispatch' }));
    fireEvent.click(screen.getByLabelText(/High priority/));
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(onSave).toHaveBeenCalledWith(expect.objectContaining({ id: 1, groupId: 3, highPriority: true }));
  });

  it('keeps a failed group name for retry and clears it after success', async () => {
    renderManager();
    await screen.findByDisplayValue('Dispatch');
    fireEvent.click(screen.getByRole('tab', { name: /Groups/ }));
    const input = screen.getByLabelText('New group');
    fireEvent.change(input, { target: { value: 'County' } });
    fetchMock.mockResolvedValueOnce({ ok: false });
    const add = screen.getByRole('button', { name: 'Add group' });
    fireEvent.click(add);
    await screen.findByText(/Could not save scan group/);
    expect(input).toHaveValue('County');
    fireEvent.click(add);
    await waitFor(() => expect(input).toHaveValue(''));
    expect(fetchMock).toHaveBeenCalledWith('/api/scan-groups', expect.objectContaining({
      method: 'POST', body: JSON.stringify({ name: 'County', avoid: false }),
    }));
  });
});

describe('browsing channels', () => {
  beforeEach(() => {
    fetchMock.mockReset().mockImplementation(async (url: string) =>
      respond(url === '/api/scan-groups' ? [{ id: 3, name: 'Dispatch', avoid: true }] : radios('auto')));
    render(<ChannelManager open onClose={() => {}} onSave={() => {}} onDelete={() => {}}
      channels={[{ ...channels[0], groupId: 3 }, { ...channels[1], alphaTag: 'Central' }]} />);
  });

  const choose = (label: string, option: string) => {
    fireEvent.mouseDown(screen.getByRole('combobox', { name: label }));
    fireEvent.click(screen.getByRole('option', { name: option }));
  };

  it('combines search with group and status filters, including group avoidance', async () => {
    await screen.findByText('Group avoided', { exact: false });
    choose('Group', 'Dispatch');
    choose('Status', 'Avoided');
    fireEvent.change(screen.getByRole('searchbox'), { target: { value: 'FIRE 155.00' } });
    expect(screen.getByText('1 of 2 channels')).toBeVisible();
    expect(screen.getByText('Fire')).toBeVisible();
    choose('Status', 'Included');
    expect(screen.getByText('No matching channels')).toBeVisible();
    fireEvent.click(screen.getByRole('button', { name: 'Clear filters' }));
    expect(screen.getByText('2 of 2 channels')).toBeVisible();
  });

  it('keeps name order after visiting the group editor', async () => {
    await screen.findByText('Group avoided', { exact: false });
    choose('Sort by', 'Name');
    fireEvent.click(screen.getByRole('tab', { name: /Groups/ }));
    expect(screen.getByLabelText('New group')).toBeVisible();
    fireEvent.click(screen.getByRole('tab', { name: /Channels/ }));
    expect(screen.getAllByRole('listitem')[0]).toHaveTextContent('Central');
  });
});
