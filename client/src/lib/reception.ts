import type { RadioPatch } from '../hooks/useRadios';
import type { Channel, ParallelChannelState, RadiosResponse, ScannerState } from '../types';
import { sameFrequency } from './frequency';
import { gainsInUse, higherGain, isOverloaded, lowerGain, type GainKey } from './radios';
import { isFm, parseCtcss } from './tones';

type Fix =
    /** A change to the channel being edited. Nothing is saved until the user saves it. */
    | { label: string; channel: Partial<Channel> }
    /** A change to the SDR, which applies at once and to every channel on it. */
    | { label: string; radio: { id: string; label: string; patch: RadioPatch; gain: { key: GainKey; from: number; to: number } } }
    /** Turns off a live mute: a channel's own, a scan group's (its id) or a tag's. */
    | { label: string; unmute: Channel | number | string }
    /** Something in the player or the scanner, which applies at once. */
    | { label: string; action: 'volume' | 'resume' };

export interface Finding {
    id: 'held' | 'avoided' | 'group-avoided' | 'unscanned' | 'sdr' | 'encrypted' | 'muted' | 'volume'
        | 'overload' | 'tone' | 'tone-required' | 'weak' | 'frequency' | 'decoding' | 'system-ids' | 'trunk-hop' | 'trunk-silent' | 'trunk-missed';
    title: string;
    detail: string;
    /** Worth knowing, but not necessarily a problem. */
    hint?: boolean;
    fix?: Fix;
}

/** The live mutes, as the server has them. */
export interface LiveMutes {
    channels: Channel[];
    scanMutes: { id: number; name: string; muted: number }[];
    mutedGroups: string[];
}

/** Below this, in dB above the noise, digital decoding drops words and FM hisses. */
const WEAK_SNR_DB = 12;
const FAIR_SNR_DB = 18;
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

/** How well a channel comes in, in one word, or null before any call has been measured. */
export const rateReception = (live?: ParallelChannelState): 'Good' | 'Fair' | 'Poor' | null => {
    const failed = p25FailureRate(live?.quality);
    const snr = live?.snrDb;
    if (snr == null && failed == null) return null;
    if ((snr ?? Infinity) < WEAK_SNR_DB || (failed ?? 0) >= BAD_CHECK_RATE) return 'Poor';
    return (snr ?? Infinity) < FAIR_SNR_DB || (failed ?? 0) >= BAD_CHECK_RATE / 2 ? 'Fair' : 'Good';
};

/** The live readings for a saved channel: its own while fast-scanned, and its SDR's. */
export const liveReception = (channel: Channel, state?: ScannerState, radios?: RadiosResponse | null) => {
    const live = channel.id == null ? undefined : state?.parallelChannels?.find(p => p.channel.id === channel.id);
    const planned = radios?.plan.devices.find(d => channel.id != null && d.channelIds.includes(channel.id));
    const id = live?.deviceId ?? planned?.deviceId;
    return { live, planned, sdr: state?.devices?.find(d => d.id === id), radio: radios?.devices.find(d => d.id === id) };
};

const list = (frequencies: number[]) =>
    frequencies.slice(0, 4).map(f => f.toFixed(4)).join(', ') + (frequencies.length > 4 ? ` and ${frequencies.length - 4} more` : '');

/** Why a channel would not be heard here at all, however well it is received. */
export const diagnoseSilence = (
    channel: Channel, saved: Channel, mutes: LiveMutes, volume?: number,
    state?: ScannerState, radios?: RadiosResponse | null,
): Finding[] => {
    const { live, planned, sdr } = liveReception(saved, state, radios);
    const findings: Finding[] = [];

    const held = state?.manualHoldFrequency;
    if (held != null && !sameFrequency(held, saved.frequency)) findings.push({
        id: 'held',
        title: `The scanner is held on ${held.toFixed(4)} MHz`,
        detail: 'Other channels may not be heard until it scans again.',
        fix: { label: 'Resume scanning', action: 'resume' },
    });

    if (channel.avoid) findings.push({
        id: 'avoided',
        title: 'This channel is avoided',
        detail: 'It is skipped, so nothing on it is heard or recorded.',
        fix: { label: 'Stop avoiding it', channel: { avoid: false } },
    });
    else if (saved.groupAvoid) findings.push({
        id: 'group-avoided',
        title: 'Its scan group is avoided',
        detail: 'Turn off Avoid group in Manage Channels → Groups, or move the channel to another group.',
    });
    else if (!saved.avoid && saved.id != null && radios?.plan.unscannedChannelIds?.includes(saved.id)) findings.push({
        id: 'unscanned',
        title: 'No SDR is scanning this channel',
        detail: 'The SDRs are busy with other frequencies. Turn on High priority under Advanced, or avoid channels you do not need.',
    });
    else if (sdr?.isHardwareConnected === false) findings.push({
        id: 'sdr',
        title: `${sdr.label} is not receiving`,
        detail: 'Check that it is plugged in. If it is, unplug it for a few seconds, and prefer a powered USB port.',
    });

    const trunk = saved.p25Trunking && channel.p25Trunking ? live?.trunk : undefined;
    if (saved.p25Trunking && planned?.role === 'Hop') findings.push({
        id: 'trunk-hop',
        title: 'Calls on this system are not followed',
        detail: 'Its SDR hops between frequencies, but has to stay on a control channel. Give the system an SDR of its own, or only channels within 2.4 MHz of it.',
    });
    else if (trunk && !trunk.isReceiving) findings.push({
        id: 'trunk-silent',
        title: 'No control channel is heard here',
        detail: 'Calls can only be followed while it is. Check the frequency and the P25 phase. Some systems also move their control channel between a few frequencies.',
    });
    if (trunk?.missed) findings.push({
        id: 'trunk-missed',
        title: `${trunk.missed} call${trunk.missed === 1 ? ' was' : 's were'} not followed`,
        detail: trunk.outsideFrequencies.length
            ? `An SDR hears 2.4 MHz at once. Calls were also sent to ${list(trunk.outsideFrequencies)} MHz, outside that. The SDR moves by itself to where most calls are, as far as its other channels allow.`
            : 'Too many calls were on at once. List only the talkgroups you want.',
        hint: true,
    });

    if (live?.encryptedCall) findings.push({
        id: 'encrypted',
        title: 'The call on the air is encrypted',
        detail: 'It stays silent unless the channel has its key. Other calls may still be clear.',
        hint: true,
    });

    const current = mutes.channels.find(c => c.id != null && c.id === saved.id);
    if (current?.effectiveMuted) {
        const group = mutes.scanMutes.find(g => g.id === current.groupId && g.muted);
        const tag = current.tag?.trim().toUpperCase();
        // One at a time: the next one shows once this is off.
        const [by, unmute, label]: [string, Channel | number | string, string] = current.muted
            ? ['This channel is muted', current, 'Unmute the channel']
            : group
                ? [`The ${group.name} group is muted`, group.id, `Unmute ${group.name}`]
                : [`Channels tagged ${current.tag} are muted`, tag, `Unmute ${current.tag}`];
        findings.push({
            id: 'muted', title: by,
            detail: 'Calls are still recorded, but nobody hears them live.',
            fix: { label, unmute },
        });
    }

    if (volume === 0) findings.push({
        id: 'volume',
        title: 'The volume is off in this browser',
        detail: 'Nothing plays here, on any channel.',
        fix: { label: 'Turn the volume on', action: 'volume' },
    });
    return findings;
};

/**
 * What is likely to make a channel sound bad, most important first. `channel` is the channel as
 * it is being edited and `saved` as the scanner has it: the readings were taken with the latter.
 */
export const diagnose = (channel: Channel, saved: Channel, state?: ScannerState, radios?: RadiosResponse | null): Finding[] => {
    const { live, planned, sdr, radio } = liveReception(saved, state, radios);
    const findings: Finding[] = [];
    const sdrName = radio?.label ?? sdr?.label ?? 'the SDR';

    const key = planned?.role === 'Hop'
        ? (['P25', 'DMR'].includes(saved.mode) ? 'gainDigital' : 'gainAnalog')
        : gainsInUse(planned)[0];
    const setGain = (to: number): Fix | undefined => radio && key && {
        label: `Set ${sdrName} gain to ${to} dB`,
        radio: { id: radio.id, label: sdrName, patch: { [key]: to }, gain: { key, from: radio[key], to } },
    };

    if (isOverloaded(sdr?.clippedPercent)) {
        const lower = radio && key ? lowerGain(radio[key]) : null;
        findings.push({
            id: 'overload',
            title: `${sdrName} is overloaded`,
            detail: `Strong signals cut off up to ${sdr!.clippedPercent}% of its samples in the last few minutes. That can garble every channel on it.`
                + (radio && key && lower == null ? ' The gain is already low. Move the antenna away from the transmitter, or add an attenuator.' : ''),
            fix: lower != null ? setGain(lower) : undefined,
        });
    }

    const tone = isFm(channel.mode) && channel.ctcssHz == null ? parseCtcss(channel.tone) : null;
    if (tone != null) findings.push({
        id: 'tone',
        title: `The ${tone} Hz tone is not required`,
        detail: 'Static, data and other agencies on this frequency can open the channel.',
        fix: { label: 'Only open for this tone', channel: { ctcssHz: tone } },
    });

    if (live && live.snrDb == null && isFm(saved.mode) && saved.ctcssHz != null && channel.ctcssHz != null) findings.push({
        id: 'tone-required',
        title: `It only opens for the ${saved.ctcssHz} Hz tone`,
        detail: 'No call has opened it since the SDR last started. If you know it has been busy, the tone may be wrong.',
        hint: true,
        fix: { label: 'Open for any call', channel: { ctcssHz: null } },
    });

    if (live?.snrDb != null && live.snrDb < WEAK_SNR_DB) {
        // Only with room to spare: no samples cut off in the last few minutes.
        const higher = radio && key && sdr?.clippedPercent === 0 ? higherGain(radio[key]) : null;
        findings.push({
            id: 'weak',
            title: 'The signal is weak',
            detail: `Recent calls were only ${live.snrDb.toFixed(0)} dB above the noise. A better antenna, or a higher and clearer spot for it, helps most.`
                + (higher != null ? ` ${sdrName} also has room for more gain. If it then shows as overloaded, put the gain back.` : ''),
            fix: higher != null ? setGain(higher) : undefined,
        });
    }

    if (channel.mode === 'P25' && channel.p25Phase === 2 && !channel.p25Trunking && !(channel.p25Wacn && channel.p25SystemId)) findings.push({
        id: 'system-ids',
        title: 'The Phase 2 system IDs are missing',
        detail: 'Voice stays silent without the WACN, system ID and NAC, unless the frequency announces them itself.',
        hint: true,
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
        if ((channel.p25Phase ?? 1) !== (saved.p25Phase ?? 1) || filter(channel) !== filter(saved) || decoding(channel) !== decoding(saved)) findings.push({
            id: 'decoding', title, detail: 'Measured before the changes above. Save, listen to a few calls, then check again.',
        });
        else if (findings.some(f => f.id !== 'tone' && !f.hint)) findings.push({
            id: 'decoding', title, detail: 'Fix the problem above first. It is probably the cause.',
        });
        else if (saved.p25Phase !== 2 && filter(saved) !== 'p25-narrow') findings.push({
            id: 'decoding', title, detail: 'The narrow filter often helps. Change one setting at a time and listen to a few calls.',
            fix: { label: 'Use the narrow filter', channel: { bandwidth: 'p25-narrow' } },
        });
        else if (decoding(saved) !== 'auto') findings.push({
            id: 'decoding', title, detail: 'Automatic decoding can follow a system with several transmitters.',
            fix: { label: 'Use automatic decoding', channel: { p25Demodulation: 'auto' } },
        });
        else findings.push({
            id: 'decoding', title, detail: `Try ${saved.p25Phase === 2 ? 'FM' : 'C4FM'} and then Simulcast under P25 decoding, a few calls each.`,
        });
    }
    return findings;
};
