import { describe, it, expect } from 'vitest';
import { render, screen } from '@testing-library/react';
import ScannerDisplay from './ScannerDisplay';
import type { ScannerState, Channel } from '../../types';

const channel = (frequency: number): Channel =>
    ({ id: frequency, frequency, alphaTag: `CH ${frequency}`, mode: 'NFM' } as unknown as Channel);

const parallelState = (db: number): ScannerState => ({
    status: 'SCANNING',
    signalStrength: 0,
    parallelChannels: [
        { channel: channel(154.1), isActive: false, signalStrength: db, isRecording: false },
        { channel: channel(155.2), isActive: true, signalStrength: db - 3.3, isRecording: false },
    ],
});

/** Total CSS rules emotion has injected into the document so far. */
const cssRuleCount = () => Array.from(document.querySelectorAll('style'))
    .reduce((n, el) => n + (el.sheet?.cssRules.length ?? 0) + (el.sheet ? 0 : 1), 0);

describe('ScannerDisplay', () => {
    it('shows active channel power in the header and individual FastScan levels in dBFS', () => {
        render(<ScannerDisplay state={parallelState(-34)} />);
        expect(screen.getAllByText('-37.3 dBFS')).toHaveLength(2);
        expect(screen.getByText('-34.0 dBFS')).toBeVisible();
    });

    it('uses the actual handheld RSSI in a combined call, even outside the meter range', () => {
        const state = parallelState(-34);
        Object.assign(state.parallelChannels![1], { deviceId: 'dm1701', currentSignalDb: -103.5 });
        render(<ScannerDisplay state={state} />);
        expect(screen.getAllByText('-103.5 dBm')).toHaveLength(2);
    });

    it('never converts the percentage to a measurement or displays a stale idle value', () => {
        const state: ScannerState = { status: 'RECEIVING', signalStrength: 80, deviceName: 'DM-1701' };
        const { rerender } = render(<ScannerDisplay state={state} />);
        expect(screen.queryByText(/80%|dBm|dBFS/)).toBeNull();
        rerender(<ScannerDisplay state={{ ...state, currentSignalDb: -79 }} />);
        expect(screen.getByText('-79.0 dBm')).toBeVisible();
        rerender(<ScannerDisplay state={{ ...state, status: 'IDLE', currentSignalDb: -79 }} />);
        expect(screen.queryByText('-79.0 dBm')).toBeNull();
    });

    // The server sends scanner state ten times a second with a fresh float dB per parallel
    // channel. Styling the meter through `sx` made emotion inject (and keep forever) a new
    // CSS class for every distinct value, so a page left open for hours bogged down.
    it('does not add CSS rules as parallel signal levels change', () => {
        // Visit both ends of the meter first so its (bounded) colour variants are in place.
        const { rerender } = render(<ScannerDisplay state={parallelState(-60)} />);
        rerender(<ScannerDisplay state={parallelState(-10)} />);
        const before = cssRuleCount();
        for (let i = 0; i < 200; i++) {
            rerender(<ScannerDisplay state={parallelState(-60 + i * 0.237)} />);
        }
        expect(cssRuleCount()).toBe(before);
    });

    it('flags the parallel channel carrying an emergency', () => {
        const state = parallelState(-30);
        state.parallelChannels![1] = { ...state.parallelChannels![1], currentTone: 'EMRG' };
        render(<ScannerDisplay state={state} />);
        expect(screen.getByLabelText('Emergency on CH 155.2')).toBeInTheDocument();
        expect(screen.queryByLabelText('Emergency on CH 154.1')).not.toBeInTheDocument();
    });
});
