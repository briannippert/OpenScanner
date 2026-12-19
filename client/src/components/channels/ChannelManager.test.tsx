import { render as rtlRender, screen, fireEvent, within, waitFor } from '@testing-library/react';
import { ThemeProvider } from '@mui/material/styles';
import type { ReactElement } from 'react';
import { describe, it, expect, vi, beforeEach } from 'vitest';
import ChannelManager from './ChannelManager';
import theme from '../../theme/theme';
import type { Channel, RadiosResponse, ScannerState } from '../../types';
import { LiveStateContext } from '../common/LiveStateContext';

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
    expect(screen.getByRole('combobox', { name: 'P25 decoding' })).toHaveTextContent('Automatic');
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
  expect(screen.getByRole('combobox', { name: 'P25 decoding' })).toHaveTextContent('C4FM');
  const filter = screen.getByRole('combobox', { name: 'P25 filter' });
  expect(filter).toHaveTextContent('Standard');
  fireEvent.mouseDown(filter);
  fireEvent.click(screen.getByRole('option', { name: /Narrow/ }));
  expect(screen.getByRole('combobox', { name: 'P25 decoding' })).toHaveTextContent('C4FM');
  fireEvent.mouseDown(screen.getByRole('combobox', { name: 'P25 decoding' }));
  fireEvent.click(screen.getByRole('option', { name: /Simulcast/ }));
  fireEvent.click(screen.getByRole('button', { name: 'Save' }));
  expect(onSave).toHaveBeenCalledWith(expect.objectContaining({ id: 1, bandwidth: 'p25-narrow', p25Demodulation: 'lsm' }));
});

it('asks for the slot and system IDs only on P25 Phase 2', async () => {
  fetchMock.mockReset().mockImplementation(async (url: string) =>
    respond(url === '/api/scan-groups' ? [] : radios('auto')));
  const onSave = vi.fn();
  render(<ChannelManager open onClose={() => {}} channels={[{ ...channels[0], mode: 'P25', tone: '2D4' }]} onSave={onSave} onDelete={() => {}} />);
  fireEvent.click(await screen.findByRole('button', { name: 'Edit Fire' }));
  expect(screen.queryByLabelText('WACN')).not.toBeInTheDocument();
  fireEvent.mouseDown(screen.getByRole('combobox', { name: 'P25 phase' }));
  fireEvent.click(screen.getByRole('option', { name: /Phase 2/ }));
  expect(screen.queryByRole('combobox', { name: 'P25 filter' })).not.toBeInTheDocument();

  fireEvent.change(screen.getByLabelText('WACN'), { target: { value: 'BEE00' } });
  expect(screen.getByLabelText(/System ID/)).toBeRequired();
  expect(screen.getByLabelText(/^NAC/)).toBeRequired();
  fireEvent.change(screen.getByLabelText(/System ID/), { target: { value: '2D1' } });
  fireEvent.mouseDown(screen.getByRole('combobox', { name: 'Slot' }));
  fireEvent.click(screen.getByRole('option', { name: 'Slot 2' }));
  fireEvent.click(screen.getByRole('button', { name: 'Save' }));
  expect(onSave).toHaveBeenCalledWith(expect.objectContaining({ p25Phase: 2, p25Slot: 2, p25Wacn: 'BEE00', p25SystemId: '2D1', tone: '2D4' }));
});

it('turns a P25 channel into a trunked system, without asking for what it announces', () => {
  const onSave = vi.fn();
  render(<ChannelManager open onClose={() => {}} channels={[{ ...channels[0], mode: 'P25', p25Phase: 2 }]} onSave={onSave} onDelete={() => {}} />);
  fireEvent.click(screen.getByRole('button', { name: /^Edit / }));
  expect(screen.getByLabelText('WACN')).toBeInTheDocument();
  expect(screen.queryByLabelText('Talkgroups')).not.toBeInTheDocument();
  fireEvent.click(screen.getByLabelText('Trunked system'));
  expect(screen.queryByLabelText('WACN')).not.toBeInTheDocument();
  fireEvent.change(screen.getByLabelText('Talkgroups'), { target: { value: '100, 200' } });
  fireEvent.click(screen.getByRole('button', { name: 'Save' }));
  expect(onSave).toHaveBeenCalledWith(expect.objectContaining({ p25Trunking: true, p25Talkgroups: '100, 200', p25Phase: 2 }));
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

describe('the tone field', () => {
  beforeEach(() => {
    fetchMock.mockReset().mockImplementation(async (url: string) => respond(url === '/api/scan-groups' ? [] : radios('auto')));
  });
  const edit = (extra: Partial<Channel>) => {
    const onSave = vi.fn();
    render(<ChannelManager open onClose={() => {}} channels={[{ ...channels[0], ...extra }]} onSave={onSave} onDelete={() => {}} />);
    fireEvent.click(screen.getByRole('button', { name: 'Edit Fire' }));
    return onSave;
  };
  const tone = () => screen.getByRole('textbox', { name: 'Tone' });
  const only = () => screen.getByRole('switch', { name: 'Only open for this tone' });
  const save = () => fireEvent.click(screen.getByRole('button', { name: 'Save' }));

  it('says when a typed tone is only a note, and can require it', () => {
    const onSave = edit({ tone: '136.5 PL' });
    expect(tone()).toHaveValue('136.5 PL');
    expect(only()).not.toBeChecked();
    expect(screen.getByText(/only a note for now/)).toBeInTheDocument();
    fireEvent.click(only());
    expect(screen.queryByText(/only a note for now/)).not.toBeInTheDocument();
    save();
    expect(onSave).toHaveBeenCalledWith(expect.objectContaining({ ctcssHz: 136.5 }));
  });

  it('leaves both settings alone when the tone was not touched', () => {
    const onSave = edit({ tone: 'Dispatch PL', ctcssHz: 136.5 });
    expect(tone()).toHaveValue('136.5');
    expect(only()).toBeChecked();
    save();
    expect(onSave).toHaveBeenCalledWith(expect.objectContaining({ tone: 'Dispatch PL', ctcssHz: 136.5 }));
  });

  it('stops requiring a tone when the switch is off or the tone is cleared', () => {
    const onSave = edit({ tone: '', ctcssHz: 136.5 });
    fireEvent.click(only());
    save();
    expect(onSave).toHaveBeenLastCalledWith(expect.objectContaining({ tone: '136.5', ctcssHz: null }));
  });

  it('will not save a required tone the receiver cannot use', () => {
    const onSave = edit({ ctcssHz: 136.5 });
    fireEvent.change(tone(), { target: { value: 'D023' } });
    expect(screen.getByText(/Enter a CTCSS tone/)).toBeInTheDocument();
    save();
    expect(onSave).not.toHaveBeenCalled();
    fireEvent.change(tone(), { target: { value: '' } });
    save();
    expect(onSave).toHaveBeenCalledWith(expect.objectContaining({ tone: '', ctcssHz: null }));
  });

  it('cannot require a DCS code', () => {
    edit({ tone: 'D023' });
    expect(only()).toBeDisabled();
  });

  it('drops the required tone when the channel turns digital', () => {
    const onSave = edit({ ctcssHz: 136.5 });
    fireEvent.mouseDown(screen.getAllByRole('combobox')[0]);
    fireEvent.click(screen.getByRole('option', { name: 'P25 (Digital)' }));
    save();
    expect(onSave.mock.calls[0][0]).not.toHaveProperty('ctcssHz');
  });
});

it('shows what is set in the closed sections of the editor', () => {
  fetchMock.mockReset().mockResolvedValue(respond([]));
  render(<ChannelManager open onClose={() => {}} channels={[{ ...channels[0], city: 'Salem', state: 'NH', tag: 'Fire', highPriority: true }]}
    onSave={() => {}} onDelete={() => {}} />);
  fireEvent.click(screen.getByRole('button', { name: 'Edit Fire' }));
  expect(screen.getByText('Salem, NH · Fire')).toBeInTheDocument();
  expect(screen.getByText('High priority')).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Advanced' })).toHaveAttribute('aria-expanded', 'false');
  fireEvent.click(screen.getByRole('button', { name: 'Advanced' }));
  expect(screen.getByText(/High priority \(/)).toBeVisible();
});

describe('a channel that sounds bad', () => {
  const state = {
    status: 'SCANNING', signalStrength: 0,
    devices: [{ id: 'sn:A', label: 'SDR A', clippedPercent: 18 }],
    parallelChannels: [{ channel: { id: 1 }, isActive: false, signalStrength: -50, currentSignalDb: -50, snrDb: 25, isRecording: false, deviceId: 'sn:A' }],
  } as unknown as ScannerState;

  it('shows the readings and fixes the SDR gain or the channel', async () => {
    fetchMock.mockReset().mockImplementation(async (url: string) => respond(url === '/api/scan-groups' ? [] : radios('auto')));
    render(<LiveStateContext value={state}><ChannelManager open onClose={() => {}} channels={[{ ...channels[0], tone: '136.5' }]}
      onSave={() => {}} onDelete={() => {}} /></LiveStateContext>);
    await waitFor(() => expect(fetchMock).toHaveBeenCalled());
    fireEvent.click(screen.getByRole('button', { name: 'Edit Fire' }));
    expect(screen.getByTestId('reception')).toHaveTextContent('On SDR A · signal now -50 dB · recent calls 25 dB above noise');

    fireEvent.click(screen.getByRole('button', { name: 'Check the sound' }));
    expect(screen.getByText('SDR A is overloaded')).toBeInTheDocument();
    fireEvent.click(await screen.findByRole('button', { name: 'Set SDR A gain to 30 dB' }));
    expect(fetchMock).toHaveBeenCalledWith(expect.stringMatching(/\/api\/radios\/sn%3AA$/), expect.objectContaining({ method: 'PUT', body: JSON.stringify({ gainAnalog: 30 }) }));

    fireEvent.click(screen.getByRole('button', { name: 'Only open for this tone' }));
    expect(screen.getByRole('switch', { name: 'Only open for this tone' })).toBeChecked();
    expect(screen.queryByText(/tone is not required/)).not.toBeInTheDocument();
  });

  it('plays the last call, compares a gain change and undoes it', async () => {
    const gains = radios('auto');
    const call = { id: 'x', timestamp: '2026-01-02T03:04:05Z', frequency: 155, alphaTag: 'Fire', description: '', audio_path: 'x.wav' };
    fetchMock.mockReset().mockImplementation(async (url: string, init?: RequestInit) => {
      if (url.includes('/api/transmissions')) return respond({ items: [call], nextCursor: null });
      if (init?.method === 'PUT') gains.devices = gains.devices.map(d => url.endsWith('AA') ? { ...d, ...JSON.parse(String(init.body)) } : d);
      return respond(url === '/api/scan-groups' ? [] : { ...gains });
    });
    render(<LiveStateContext value={state}><ChannelManager open onClose={() => {}} channels={channels}
      onSave={() => {}} onDelete={() => {}} /></LiveStateContext>);
    fireEvent.click(screen.getByRole('button', { name: 'Edit Fire' }));
    fireEvent.click(screen.getByRole('button', { name: 'Check the sound' }));
    expect(await screen.findByLabelText('Last call')).toHaveAttribute('src', '/audio/x.wav');

    fireEvent.click(await screen.findByRole('button', { name: 'Set SDR A gain to 30 dB' }));
    expect(await screen.findByText('SDR A gain changed from automatic to 30 dB')).toBeInTheDocument();
    expect(screen.getByText(/Before: recent calls 25 dB above noise/)).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Put the gain back to automatic' }));
    await waitFor(() => expect(screen.queryByText(/gain changed/)).not.toBeInTheDocument());
    expect(gains.devices[0].gainAnalog).toBe(0);
  });
});
