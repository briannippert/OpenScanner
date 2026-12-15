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
