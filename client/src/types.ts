export type ChannelKeyType = 'adp' | 'des' | 'aes128' | 'aes256' | 'basic' | 'rc4';

/** A decryption key on a P25 or DMR channel. */
export interface ChannelKey {
    type: ChannelKeyType;
    /** The key ID sent over the air; 0 for Basic Privacy. Absent only while it is being entered. */
    keyId?: number;
    /** Whether the server has a key saved for this entry. */
    hasKey?: boolean;
    /** Only ever sent, never received. Absent keeps the saved key. */
    key?: string;
}

export interface Channel {
    id?: number;
    frequency: number;
    license: string;
    type: string;
    tone: string;
    ctcssHz?: number | null;
    alphaTag: string;
    description: string;
    mode: string;
    tag: string;
    avoid: boolean;
    muted?: boolean;
    effectiveMuted?: boolean;
    highPriority?: boolean;
    groupId?: number | null;
    groupAvoid?: boolean;
    dmrSlot?: number;
    dmrColorCode?: number;
    dmrTalkgroup?: number;
    /** The SDR this channel is pinned to in Manual assignment mode; null/absent lets the planner place it. */
    sdrDeviceId?: string | null;
    /** What listens to it when a DM-1701 and SDRs run together; absent means an SDR. */
    receiver?: 'DM1701' | 'SDR' | null;
    /** City/state this channel serves; grounds AI address lookups for its calls. */
    city?: string | null;
    state?: string | null;
    /**
     * Analog FM channel width: 'narrow' (12.5 kHz) or 'wide' (25 kHz). Null/absent uses the
     * mode's default (NFM narrow, FM wide). Sets the receive filter; ignored for digital.
     */
    p25Demodulation?: 'auto' | 'lsm' | null;
    /** 2 for P25 Phase 2 (TDMA); absent means Phase 1. */
    p25Phase?: number | null;
    /** The Phase 2 slot to hear, or both when absent. */
    p25Slot?: number | null;
    /** A Phase 2 system's IDs, in hex. With the NAC (`tone`) they unscramble its voice. */
    p25Wacn?: string | null;
    p25SystemId?: string | null;
    /** The control channel of a trunked system, whose calls are followed to other frequencies. */
    p25Trunking?: boolean;
    /** The only talkgroups to follow, comma separated; all when absent. */
    p25Talkgroups?: string | null;
    bandwidth?: 'narrow' | 'wide' | 'p25-narrow' | null;
    /** Decryption keys for P25 and DMR. */
    encryptionKeys?: ChannelKey[] | null;
}

/** One call on a trunked system. It is active while there is voice. */
export interface TrunkCall {
    frequency: number;
    /** The Phase 2 slot. */
    slot?: number | null;
    talkgroupId: number;
    sourceId?: number | null;
    isActive: boolean;
    isRecording: boolean;
    signalStrength: number;
}

export interface TrunkState {
    /** Whether control messages are arriving. */
    isReceiving: boolean;
    wacn?: string | null;
    systemId?: string | null;
    nac?: string | null;
    calls: TrunkCall[];
    /** Calls followed, and calls that could not be, since the SDR last started. */
    followed: number;
    missed: number;
    /** Frequencies of calls outside what the SDR can hear at once, in MHz. */
    outsideFrequencies: number[];
}

export interface ParallelChannelState {
    channel: Channel;
    isActive: boolean;
    signalStrength: number;
    currentSignalDb?: number | null;
    /** How far above the idle noise recent transmissions peaked, in dB. */
    snrDb?: number | null;
    isRecording: boolean;
    sourceID?: number;
    targetID?: number;
    speakerChain?: string;
    currentTone?: string;
    /**
     * Measured frequency error of the received carrier, in Hz, or absent when idle. Over a
     * transmitter known to be on-frequency this is the dongle's crystal error.
     */
    measuredOffsetHz?: number;
    calibration?: { samples: number; offsetHz: number; madHz: number } | null;
    quality?: { checks: number; errors: number; ldu2Checks?: number; ldu2Errors?: number } | null;
    /** The SDR carrying this channel. */
    deviceId?: string;
    /** Describes the encrypted call on the air, if the channel has no key for it. */
    encryptedCall?: string | null;
    /** Only on a trunked system's control channel. The channel is active while any of its calls is. */
    trunk?: TrunkState | null;
}

export interface ScannerState {
    status: 'SCANNING' | 'RECEIVING' | 'MONITORING' | 'IDLE' | 'DEBUG';
    isHardwareConnected?: boolean;
    deviceName?: string;
    devicePort?: string;
    currentFrequency?: number;
    currentChannel?: Channel;
    /** Describes the encrypted call on the current channel, if it has no key for it. */
    encryptedCall?: string | null;
    signalStrength: number; // 0-100
    currentSignalDb?: number | null;
    isAudioStreaming?: boolean;
    squelch?: number;
    gain?: number;
    ppm?: number;
    rfSpectrum?: { frequency: number, db: number }[];
    gps?: {
        lat: number;
        lon: number;
        alt: number;
        speed: number;
        time: string;
        fix: number;
        sats: number;
        satsVisible?: number;
    };
    manualHoldFrequency?: number;
    lastTranscription?: string;
    sourceID?: number;
    targetID?: number;
    speakerChain?: string;
    currentTone?: string;
    lastDetectedTone?: string;
    parallelChannels?: ParallelChannelState[];
    /** Live state of each SDR. */
    devices?: SdrDeviceState[];
}

/** `Radio` is a DM-1701 beside the SDRs: it has no tuner settings here. */
type SdrRole = 'FastScan' | 'Hop' | 'Idle' | 'Radio';
type GainClass = 'Analog' | 'Digital' | 'Mixed';

/** Live state of one SDR, broadcast with the scanner state. */
export interface SdrDeviceState {
    id: string;
    label: string;
    product: string;
    serial: string;
    attached: boolean;
    enabled: boolean;
    role: SdrRole;
    status: ScannerState['status'];
    isHardwareConnected: boolean;
    gainClass: GainClass;
    gain?: number;
    centerFrequency?: number;
    currentFrequency?: number;
    frequencies: number[];
    /** Worst share of clipped samples in the last few minutes, in percent. */
    clippedPercent?: number | null;
}

/** One dongle and its stored settings (GET /api/radios). */
export interface Radio {
    id: string;
    label: string;
    serial: string;
    product: string;
    attached: boolean;
    index?: number | null;
    serialIsUnique: boolean;
    enabled: boolean;
    ppm: number;
    gainAnalog: number;
    gainDigital: number;
    gainMixed: number;
    role: SdrRole;
}

/** What one SDR carries under a plan. */
export interface PlanDevice {
    deviceId: string;
    label: string;
    role: SdrRole;
    gainClass: GainClass;
    gain: number;
    centerFrequency?: number | null;
    spanMHz: number;
    frequencies: number[];
    channelIds: number[];
}

/** Which SDR carries each channel. */
export interface SdrPlan {
    totalChannels: number;
    fastScanned: number;
    scanned: number;
    devices: PlanDevice[];
    autoPlacedChannelIds: number[];
    unscannedChannelIds: number[];
}

export type AssignmentMode = 'auto' | 'manual';

/** What the scanner receives with: SDRs, a radio that keeps its own channels in zones, or both. */
export interface ReceiverInfo {
  name: string;
  /** There are only SDRs: no zones, and a channel list edited here. */
  isSdr: boolean;
  /** There are SDRs, alone or beside the radio: gain, squelch, monitor and spectrum. */
  hasSdr: boolean;
  zones: string[];
  /** The zone being scanned, as an index into `zones`. */
  zone: number | null;
}

export interface RadiosResponse {
    mode: AssignmentMode;
    devices: Radio[];
    plan: SdrPlan;
    warnings: string[];
}

export interface CallLog {
    id: string;
    timestamp: string;
    frequency: number;
    alphaTag: string;
    description: string;
    lat?: number;
    lon?: number;
    audio_path?: string;
    duration?: number;
    transcription?: string;
    sourceID?: number;
    targetID?: number;
    speakerChain?: string;
    detectedTone?: string;
    isFavorite?: boolean;
    /** AI call analysis, when the remote server produced one (see /api/ai). */
    insight?: TransmissionInsight | null;
}

/** AI analysis of one transmission (remote WhisperServer /transmission). */
export interface TransmissionInsight {
    transmissionId: string;
    analyzedAt: string;
    /** False for routine chatter. */
    isIncident: boolean;
    callType?: string | null;
    service?: string | null;
    summary?: string | null;
    incidentStatus?: string | null;
    address?: string | null;
    placeName?: string | null;
    crossStreet?: string | null;
    city?: string | null;
    state?: string | null;
    matchedAddress?: string | null;
    lat?: number | null;
    lon?: number | null;
    /** Groups transmissions about the same incident; null for routine or unlocated calls. */
    incidentId?: string | null;
}

/** A geolocated incident for the map (GET /api/ai/calls). */
export interface MapCall {
    id: string;
    timestamp: string;
    frequency: number;
    alphaTag: string;
    audio_path?: string | null;
    duration?: number | null;
    transcription?: string | null;
    /** The fire tone-out heard in the call, or EMRG for a radio emergency; absent from older servers. */
    detectedTone?: string | null;
    callType?: string | null;
    service?: string | null;
    summary?: string | null;
    incidentStatus?: string | null;
    address?: string | null;
    placeName?: string | null;
    matchedAddress?: string | null;
    lat: number;
    lon: number;
    /** Calls sharing this are the same incident (same service, same spot, close in time). */
    incidentId?: string | null;
    /** The incident's AI summary, once it has 2+ calls and the AI server supports it. */
    incidentSummary?: IncidentSummary | null;
}

/** An incident call that may have no location (GET /api/ai/incidents). */
export type IncidentCall = Omit<MapCall, 'lat' | 'lon'> & { lat?: number | null; lon?: number | null };

/** One step of an incident, from the AI server. */
interface IncidentTimelineEntry {
    callId: string;
    time?: string | null;
    unit?: string | null;
    event: string;
}

/**
 * An AI summary of a whole incident (also sent live as INCIDENT_SUMMARY). Shown as returned:
 * the server has already dropped statements the transmissions don't support.
 */
export interface IncidentSummary {
    incidentId: string;
    headline?: string | null;
    summary?: string | null;
    callType?: string | null;
    status?: string | null;
    units: string[];
    timeline: IncidentTimelineEntry[];
    /** Latest status heard for each fire or EMS unit; absent from older servers. */
    unitStatuses?: { unit: string; status: string; since: string }[];
    omitted: number;
    callCount: number;
    updatedAt: string;
}

/** GET /api/ai/capabilities */
export interface AiCapabilities {
    supported: boolean;
    enabled: boolean;
}

export interface FireToneSet {
    channelFrequency?: number | null;
    id?: number;
    name: string;
    frequencyA: number;
    frequencyB: number;
    description?: string;
}

export interface RadioEvent {
    id: string;
    timestamp: string;
    /** TONE_OUT: fire tone-out. EMERGENCY: a radio emergency (P25 LCW flag or MDC1200). */
    type: 'TONE_OUT' | 'EMERGENCY' | 'MDC_PTT';
    label: string;
    frequency: number;
    alphaTag?: string;
    toneA?: number;
    toneB?: number;
    /** Radio (unit) ID, when known (EMERGENCY / MDC_PTT). */
    unitId?: number;
    transmissionId?: string;
}

/** A per-channel display name for a source ID (SRC) or talkgroup (TG). */
/** The user's change to one 10-code; the default lists ship with the app (see lib/tenCodes). */
export interface TenCodeOverride {
    /** Two-letter state code, or "ALL" for the common list. */
    state: string;
    /** What follows "10-", e.g. "50" or "70L". */
    code: string;
    meaning: string;
    hidden: boolean;
}

export interface RadioAlias {
    id?: number;
    kind: 'SRC' | 'TG';
    value: number;
    name: string;
    alphaTag: string;
    frequency: number;
}

/** A distinct SRC/TG seen on a channel within the lookback window. */
export interface AliasCandidate {
    alphaTag: string;
    frequency: number;
    kind: 'SRC' | 'TG';
    value: number;
    count: number;
    lastSeen?: string;
}

export type UpdateState = 'idle' | 'checking' | 'available' | 'updating' | 'success' | 'failed';

/** Release train: stable follows promoted releases, beta gets each main build first. */
export type UpdateChannel = 'stable' | 'beta';

export interface UpdateStatus {
    state: UpdateState;
    currentVersion: string;
    currentCommit: string;
    /** Missing from servers that predate release trains, which are always stable. */
    channel?: UpdateChannel;
    /** The latest release on the train is a beta not yet promoted to stable. */
    latestIsPrerelease?: boolean;
    latestTag?: string;
    latestName?: string;
    releaseNotes?: string;
    releaseUrl?: string;
    updateAvailable: boolean;
    phase?: string;
    log: string[];
    error?: string;
    lastCheckedUtc?: string;
}

/** A single live self-update progress message from the control WebSocket. */
export interface UpdateProgress {
    phase: string;
    line: string;
    state: UpdateState;
}

declare global {
    interface Window {
        audioCtx?: AudioContext;
        webkitAudioContext?: typeof AudioContext;
        nextStartTime?: number;
    }
}
