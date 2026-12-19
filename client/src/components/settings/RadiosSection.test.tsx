import { render as rtlRender, screen, fireEvent, within } from '@testing-library/react';
import { ThemeProvider } from '@mui/material/styles';
import type { ReactElement } from 'react';
import { describe, it, expect, vi } from 'vitest';
import RadiosSection from './RadiosSection';
import { planSummary, roleSummary } from '../../lib/radios';
import theme from '../../theme/theme';
import type { Radio, RadiosResponse, ScannerState } from '../../types';

const render = (ui: ReactElement) => rtlRender(<ThemeProvider theme={theme}>{ui}</ThemeProvider>);

const radio = (id: string, label: string, extra: Partial<Radio> = {}): Radio => ({
  id, label, serial: id.replace('sn:', ''), product: 'RTL2838UHIDIR', attached: true, index: 0,
  serialIsUnique: true, enabled: true, ppm: 0, gainAnalog: 40, gainDigital: 30, gainMixed: 35, role: 'FastScan',
  ...extra,
});

const response = (): RadiosResponse => ({
  mode: 'auto',
  devices: [radio('sn:A', 'Roof'), radio('sn:B', 'Attic', { role: 'Hop', index: 1 })],
  plan: {
    totalChannels: 5,
    fastScanned: 3,
    scanned: 5,
    devices: [
      { deviceId: 'sn:A', label: 'Roof', role: 'FastScan', gainClass: 'Digital', gain: 30, centerFrequency: 155.2, spanMHz: 0.4, frequencies: [155.0, 155.2, 155.4], channelIds: [1, 2, 3] },
      { deviceId: 'sn:B', label: 'Attic', role: 'Hop', gainClass: 'Analog', gain: 40, spanMHz: 300, frequencies: [460.0, 851.0], channelIds: [4, 5] },
    ],
    autoPlacedChannelIds: [],
    unscannedChannelIds: [],
  },
  warnings: [],
});

const renderSection = (overrides: Partial<React.ComponentProps<typeof RadiosSection>> = {}) => {
  const props = {
    radios: response(),
    error: null,
    onSetMode: vi.fn(),
    onUpdate: vi.fn(),
    onForget: vi.fn(),
    onRescan: vi.fn(),
    ...overrides,
  };
  render(<RadiosSection {...props} />);
  return props;
};

describe('planSummary', () => {
  it('counts fast-scanned channels and names the hopper', () => {
    expect(planSummary(response().plan)).toBe('3 of 5 channels fast-scanned across 2 SDRs · 2 hopping on Attic');
  });

  it('reports unscanned channels', () => {
    const plan = { ...response().plan, unscannedChannelIds: [9] };
    expect(planSummary(plan)).toContain('1 not scanned');
  });
});

describe('roleSummary', () => {
  it('describes a fast-scan window by its range', () => {
    expect(roleSummary(response().plan.devices[0])).toBe('Fast scan 155.000–155.400 MHz · 3 channels');
  });

  it('describes an idle SDR', () => {
    expect(roleSummary(undefined)).toMatch(/^Idle/);
  });
});

describe('RadiosSection', () => {
  it('shows a card per dongle with what it is doing', () => {
    renderSection();
    expect(screen.getByDisplayValue('Roof')).toBeInTheDocument();
    expect(screen.getByDisplayValue('Attic')).toBeInTheDocument();
    expect(screen.getByText(/Hopping · 2 channels/)).toBeInTheDocument();
    expect(screen.getByTestId('plan-summary')).toHaveTextContent('3 of 5');
  });

  it('switches mode', () => {
    const props = renderSection();
    fireEvent.click(screen.getByRole('button', { name: 'Manual' }));
    expect(props.onSetMode).toHaveBeenCalledWith('manual');
  });

  const card = (id: string) => within(screen.getByTestId(`radio-${id}`));

  it('shows only the gain in use, with the others under Advanced', () => {
    renderSection();
    expect(card('sn:A').getByRole('spinbutton', { name: 'Gain in dB' })).toHaveValue(30);
    expect(card('sn:A').queryByRole('spinbutton', { name: 'Analog gain in dB' })).not.toBeInTheDocument();
    fireEvent.click(card('sn:A').getByRole('button', { name: 'Advanced' }));
    expect(card('sn:A').getByRole('spinbutton', { name: 'Analog gain in dB' })).toHaveValue(40);
    expect(card('sn:A').getByRole('spinbutton', { name: 'Mixed gain in dB' })).toHaveValue(35);
  });

  it('shows both gains of an SDR that hops between analog and digital channels', () => {
    const radios = response();
    radios.plan.devices[1].gainClass = 'Mixed';
    renderSection({ radios });
    expect(card('sn:B').getByRole('spinbutton', { name: 'Analog gain in dB' })).toHaveValue(40);
    expect(card('sn:B').getByRole('spinbutton', { name: 'Digital gain in dB' })).toHaveValue(30);
  });

  it('switches between automatic and manual gain', () => {
    const radios = response();
    radios.devices[1].gainAnalog = 0;
    const props = renderSection({ radios });
    fireEvent.click(card('sn:A').getByRole('button', { name: 'Gain: Automatic' }));
    expect(props.onUpdate).toHaveBeenLastCalledWith('sn:A', { gainDigital: 0 });
    expect(card('sn:B').queryByRole('spinbutton', { name: 'Gain in dB' })).not.toBeInTheDocument();
    fireEvent.click(card('sn:B').getByRole('button', { name: 'Gain: Manual' }));
    expect(props.onUpdate).toHaveBeenLastCalledWith('sn:B', { gainAnalog: 30 });
  });

  it('warns about an overloaded SDR and lowers the gain in use', () => {
    const state = (clippedPercent: number) => ({ status: 'SCANNING', signalStrength: 0, devices: [
      { id: 'sn:A', clippedPercent }, { id: 'sn:B', clippedPercent: 0.2 }] }) as unknown as ScannerState;
    const props = renderSection({ scannerState: state(17.5) });
    expect(card('sn:A').getByText(/Overloaded: lower the gain/)).toBeInTheDocument();
    expect(card('sn:B').queryByText(/Overloaded/)).not.toBeInTheDocument();
    fireEvent.click(card('sn:A').getByRole('button', { name: 'Set to 24 dB' }));
    expect(props.onUpdate).toHaveBeenCalledWith('sn:A', { gainDigital: 24 });
  });

  /** Each save restarts the SDR, so a gain is only saved when the edit is finished. */
  it('saves a gain on blur, not on every keystroke', () => {
    const props = renderSection();
    const gain = card('sn:A').getByLabelText('Gain in dB');
    fireEvent.change(gain, { target: { value: '28' } });
    expect(props.onUpdate).not.toHaveBeenCalled();

    fireEvent.blur(gain);
    expect(props.onUpdate).toHaveBeenCalledWith('sn:A', { gainDigital: 28 });
  });

  it('rejects an out-of-range gain', () => {
    const props = renderSection();
    const gain = card('sn:A').getByLabelText('Gain in dB');
    fireEvent.change(gain, { target: { value: '99' } });
    fireEvent.blur(gain);
    expect(props.onUpdate).not.toHaveBeenCalled();
    expect(gain).toHaveValue(30);
  });

  it('offers the ppm measured on that dongle only', () => {
    const scannerState = {
      status: 'SCANNING', signalStrength: 0,
      parallelChannels: [{
        channel: { frequency: 155.0, alphaTag: 'Fire' }, isActive: true, signalStrength: -40,
        isRecording: false, calibration: { samples: 32, offsetHz: 1550, madHz: 35 }, deviceId: 'sn:A',
      }],
    } as unknown as ScannerState;
    const props = renderSection({ scannerState });

    // The tooltip names the button after the measurement; its text is the action.
    const apply = screen.getByText('Apply -10 ppm');
    expect(screen.getAllByText(/^Apply /)).toHaveLength(1);
    expect(screen.getByRole('button', { name: /Measured on Fire: 1550 Hz/ })).toBe(apply.closest('button'));
    fireEvent.click(apply);
    expect(props.onUpdate).toHaveBeenCalledWith('sn:A', { ppm: -10 });
  });

  it('marks an unplugged dongle', () => {
    const radios = response();
    radios.devices[1] = { ...radios.devices[1], attached: false };
    renderSection({ radios });
    expect(screen.getByText('UNPLUGGED')).toBeInTheDocument();
  });

  it('offers removal only for unplugged dongles and confirms it', () => {
    const radios = response();
    radios.devices[1] = { ...radios.devices[1], attached: false };
    const props = renderSection({ radios });

    expect(screen.queryByRole('button', { name: 'Remove Roof' })).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Remove Attic' }));
    expect(screen.getByText(/clears channels pinned to it/)).toBeInTheDocument();
    expect(props.onForget).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole('button', { name: 'Remove SDR' }));
    expect(props.onForget).toHaveBeenCalledWith('sn:B');
  });

  it('shows warnings', () => {
    const radios = { ...response(), warnings: ['Some SDRs share a serial number'] };
    renderSection({ radios });
    expect(screen.getByText('Some SDRs share a serial number')).toBeInTheDocument();
  });
});
