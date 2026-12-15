import { expect, it } from 'vitest';
import type { ScannerState } from '../types';
import { calibration } from './radios';

const sample = (offsetHz: number, samples = 51, madHz = 40) => ({
    deviceId: 'sn:A', channel: { frequency: 155 }, calibration: { samples, madHz, offsetHz },
});
const state = (...parallelChannels: ReturnType<typeof sample>[]) => ({ parallelChannels } as unknown as ScannerState);

it('applies residual tuning in the correct direction only on the matching receiver', () => {
    const data = state(sample(-310));
    expect(calibration(data, 3, 'sn:A')?.ppm).toBe(5);
    expect(calibration(data, 3, 'sn:B')).toBeNull();
});

it('withholds suggestions on short, noisy or inconsistent reference signals', () => {
    expect(calibration(state(sample(310, 10)), 0)).toBeNull();
    expect(calibration(state(sample(310, 51, 140)), 0)).toBeNull();
    expect(calibration(state(sample(310), sample(-310)), 0)).toBeNull();
});
