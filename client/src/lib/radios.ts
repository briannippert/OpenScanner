import type { PlanDevice, ScannerState, SdrPlan } from '../types';

/** One line describing a plan's coverage, e.g. "5 of 7 channels fast-scanned across 2 SDRs · 2 hopping on SDR 2". */
export const planSummary = (plan: SdrPlan): string => {
    const busy = plan.devices.filter(d => d.role !== 'Idle');
    const parts = [
        `${plan.fastScanned} of ${plan.totalChannels} channel${plan.totalChannels === 1 ? '' : 's'} fast-scanned` +
        ` across ${busy.length} SDR${busy.length === 1 ? '' : 's'}`,
        ...busy.filter(d => d.role === 'Hop').map(d => `${d.frequencies.length} hopping on ${d.label}`),
    ];
    if (plan.unscannedChannelIds.length > 0) parts.push(`${plan.unscannedChannelIds.length} not scanned`);
    return parts.join(' · ');
};

/** What an SDR is doing, e.g. "Fast scan 155.000–156.200 MHz · 6 channels". */
export const roleSummary = (p?: PlanDevice): string => {
    if (!p || p.role === 'Idle') return 'Idle: no channels assigned';
    const n = `${p.frequencies.length} channel${p.frequencies.length === 1 ? '' : 's'}`;
    if (p.role === 'Hop') return `Hopping · ${n} (one at a time)`;
    const lo = Math.min(...p.frequencies).toFixed(3);
    const hi = Math.max(...p.frequencies).toFixed(3);
    return lo === hi ? `Fast scan ${lo} MHz` : `Fast scan ${lo}–${hi} MHz · ${n}`;
};

/** A positive baseband residual means the tuner is low. librtlsdr adds the
 * correction to its reference clock, so subtract the residual from -p. */
export function calibration(state: ScannerState | undefined, current: number, deviceId?: string, single = false) {
    const candidates = (state?.parallelChannels ?? []).flatMap(pc => {
        if (deviceId && pc.deviceId !== deviceId && !(single && !pc.deviceId)) return [];
        const m = pc.calibration;
        if (!m || m.samples < 21 || m.madHz > 100 || !(pc.channel.frequency > 0)) return [];
        const ppm = Math.round(Math.trunc(current) - m.offsetHz / pc.channel.frequency);
        if (!Number.isFinite(ppm) || Math.abs(ppm) > 500) return [];
        return [{ ...m, ppm, label: pc.channel.alphaTag || pc.channel.frequency + ' MHz' }];
    });
    if (!candidates.length) return null;
    // Different transmitters can have their own offsets. Reject contradictory references.
    candidates.sort((a, b) => a.ppm - b.ppm);
    if (candidates[candidates.length - 1].ppm - candidates[0].ppm > 1) return null;
    return candidates.sort((a, b) => b.samples - a.samples || a.madHz - b.madHz)[0];
}

export type GainKey = 'gainAnalog' | 'gainDigital' | 'gainMixed';

export const GAIN_KEYS: GainKey[] = ['gainAnalog', 'gainDigital', 'gainMixed'];

/** The gains an SDR uses with its present channels. A hopping SDR switches gain with each channel. */
export const gainsInUse = (planned?: PlanDevice): GainKey[] => {
    if (!planned || planned.role === 'Idle') return [];
    if (planned.gainClass === 'Mixed') return planned.role === 'Hop' ? ['gainAnalog', 'gainDigital'] : ['gainMixed'];
    return [planned.gainClass === 'Digital' ? 'gainDigital' : 'gainAnalog'];
};

/** Where Manual gain starts, in dB: below what automatic gain usually picks, and enough for most antennas. */
export const MANUAL_GAIN = 30;

/** The next gain to try when `gain` overloads the SDR (0 is automatic), or null when it is already low. */
export const lowerGain = (gain: number): number | null =>
    gain === 0 ? MANUAL_GAIN : gain > 6 ? Math.round((gain - 6) * 10) / 10 : null;

/** The highest gain suggested for a weak channel. Above it, most SDRs overload sooner than they hear better. */
const HIGHEST_SUGGESTED_GAIN = 42;

/** The next gain to try for a weak signal, or null on automatic or when it is already high. */
export const higherGain = (gain: number): number | null =>
    gain > 0 && gain + 6 <= HIGHEST_SUGGESTED_GAIN ? Math.round((gain + 6) * 10) / 10 : null;

export const gainName = (gain: number) => gain === 0 ? 'automatic' : `${gain} dB`;

/** Clipped samples, in percent, from which an SDR counts as overloaded. A healthy one stays near zero. */
const OVERLOAD_PERCENT = 1;

export const isOverloaded = (clippedPercent: number | null | undefined) => (clippedPercent ?? 0) >= OVERLOAD_PERCENT;
