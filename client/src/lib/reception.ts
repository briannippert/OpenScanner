import type { RadioPatch } from '../hooks/useRadios';
import type { Channel, ParallelChannelState, RadiosResponse, ScannerState } from '../types';
import { gainsInUse, isOverloaded, lowerGain } from './radios';
import { isFm, parseCtcss } from './tones';

type Fix =
    /** A change to the channel being edited. Nothing is saved until the user saves it. */
    | { label: string; channel: Partial<Channel> }
    /** A change to the SDR, which applies at once and to every channel on it. */
    | { label: string; radio: { id: string; label: string; patch: RadioPatch } };

export interface Finding {
    id: 'overload' | 'tone' | 'weak' | 'frequency' | 'decoding';
    title: string;
    detail: string;
    fix?: Fix;
}

/** Below this, in dB above the noise, digital decoding drops words and FM hisses. */
const WEAK_SNR_DB = 12;
/** Fewer P25 checks than this say nothing about the failure rate. */
const MIN_CHECKS = 10;
const BAD_CHECK_RATE = 0.1;

/** The share of recent P25 checks that failed, taking the worse kind, or null without enough of them. */
export const p25FailureRate = (quality: ParallelChannelState['quality']): number | null => {
    if (!quality) return null;
    const rates = [[quality.errors, quality.checks], [quality.ldu2Errors ?? 0, quality.ldu2Checks ?? 0]]
        .filter(([, checks]) => checks >= MIN_CHECKS)
        .map(([errors, checks]) => errors / checks);
    return rates.length ? Math.max(...rates) : null;
};

/** The live readings for a saved channel: its own while fast-scanned, and its SDR's. */
export const liveReception = (channel: Channel, state?: ScannerState, radios?: RadiosResponse | null) => {
    const live = channel.id == null ? undefined : state?.parallelChannels?.find(p => p.channel.id === channel.id);
    const planned = radios?.plan.devices.find(d => channel.id != null && d.channelIds.includes(channel.id));
    const id = live?.deviceId ?? planned?.deviceId;
    return { live, planned, sdr: state?.devices?.find(d => d.id === id), radio: radios?.devices.find(d => d.id === id) };
};

/**
 * What is likely to make a channel sound bad, most important first. `channel` is the channel as
 * it is being edited and `saved` as the scanner has it: the readings were taken with the latter.
 */
export const diagnose = (channel: Channel, saved: Channel, state?: ScannerState, radios?: RadiosResponse | null): Finding[] => {
    const { live, planned, sdr, radio } = liveReception(saved, state, radios);
    const findings: Finding[] = [];
    const sdrName = radio?.label ?? sdr?.label ?? 'the SDR';

    if (isOverloaded(sdr?.clippedPercent)) {
        const key = planned?.role === 'Hop'
            ? (['P25', 'DMR'].includes(saved.mode) ? 'gainDigital' : 'gainAnalog')
            : gainsInUse(planned)[0];
        const lower = radio && key ? lowerGain(radio[key]) : null;
        findings.push({
            id: 'overload',
            title: `${sdrName} is overloaded`,
            detail: `Strong signals cut off up to ${sdr!.clippedPercent}% of its samples in the last few minutes. That can garble every channel on it.`
                + (radio && key && lower == null ? ' The gain is already low. Move the antenna away from the transmitter, or add an attenuator.' : ''),
            ...(radio && key && lower != null
                ? { fix: { label: `Set ${sdrName} gain to ${lower} dB`, radio: { id: radio.id, label: sdrName, patch: { [key]: lower } } } } : {}),
        });
    }

    const tone = isFm(channel.mode) && channel.ctcssHz == null ? parseCtcss(channel.tone) : null;
    if (tone != null) findings.push({
        id: 'tone',
        title: `The ${tone} Hz tone is not required`,
        detail: 'Static, data and other agencies on this frequency can open the channel.',
        fix: { label: 'Only open for this tone', channel: { ctcssHz: tone } },
    });

    if (live?.snrDb != null && live.snrDb < WEAK_SNR_DB) findings.push({
        id: 'weak',
        title: 'The signal is weak',
        detail: `Recent calls were only ${live.snrDb.toFixed(0)} dB above the noise. A better antenna, or a higher and clearer spot for it, helps most.`,
    });

    const offset = live?.calibration;
    const digital = saved.mode === 'P25' || saved.mode === 'DMR';
    if (offset && offset.samples >= 21 && offset.madHz <= 100 && Math.abs(offset.offsetHz) >= (digital ? 600 : 1500)) findings.push({
        id: 'frequency',
        title: `Received ${Math.abs(Math.round(offset.offsetHz))} Hz off frequency`,
        detail: `If other channels on ${sdrName} are off too, correct its PPM in Settings → Radios. Otherwise check the channel's frequency.`,
    });

    const failed = saved.mode === 'P25' && channel.mode === 'P25' ? p25FailureRate(live?.quality) : null;
    if (failed != null && failed >= BAD_CHECK_RATE) {
        const filter = (c: Channel) => c.bandwidth ?? null;
        const decoding = (c: Channel) => c.p25Demodulation ?? null;
        const title = `${Math.round(failed * 100)}% of P25 checks failed`;
        if (filter(channel) !== filter(saved) || decoding(channel) !== decoding(saved)) findings.push({
            id: 'decoding', title, detail: 'Measured before the changes above. Save, listen to a few calls, then check again.',
        });
        else if (findings.some(f => f.id !== 'tone')) findings.push({
            id: 'decoding', title, detail: 'Fix the problem above first. It is probably the cause.',
        });
        else if (filter(saved) !== 'p25-narrow') findings.push({
            id: 'decoding', title, detail: 'The narrow filter often helps. Change one setting at a time and listen to a few calls.',
            fix: { label: 'Use the narrow filter', channel: { bandwidth: 'p25-narrow' } },
        });
        else if (decoding(saved) !== 'auto') findings.push({
            id: 'decoding', title, detail: 'Automatic decoding can follow a system with several transmitters.',
            fix: { label: 'Use automatic decoding', channel: { p25Demodulation: 'auto' } },
        });
        else findings.push({
            id: 'decoding', title, detail: 'Try C4FM and then Simulcast under P25 decoding, a few calls each.',
        });
    }
    return findings;
};
