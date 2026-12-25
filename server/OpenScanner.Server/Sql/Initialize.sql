CREATE TABLE IF NOT EXISTS transmissions (
    id TEXT PRIMARY KEY,
    timestamp DATETIME DEFAULT CURRENT_TIMESTAMP,
    frequency REAL,
    alphaTag TEXT,
    description TEXT,
    lat REAL,
    lon REAL,
    alt REAL,
    audio_path TEXT,
    duration REAL,
    transcription TEXT,
    detectedTone TEXT,
    sourceID INTEGER,
    targetID INTEGER
);

CREATE TABLE IF NOT EXISTS fire_tones (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    name TEXT,
    frequencyA REAL,
    frequencyB REAL,
    channelFrequency REAL,
    description TEXT
);

CREATE TABLE IF NOT EXISTS aliases (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    kind TEXT NOT NULL,          -- 'SRC' | 'TG'
    value INTEGER NOT NULL,
    name TEXT NOT NULL,
    alphaTag TEXT NOT NULL,
    frequency REAL NOT NULL,
    UNIQUE(kind, value, alphaTag, frequency)
);

-- The user's changes to the 10-code lists that ship with the client. state is a two-letter
-- code, or 'ALL' for the common list; code is what follows "10-" (e.g. '50', '70L').
CREATE TABLE IF NOT EXISTS ten_code_overrides (
    state TEXT NOT NULL,
    code TEXT NOT NULL,
    meaning TEXT NOT NULL DEFAULT '',
    hidden INTEGER NOT NULL DEFAULT 0,
    PRIMARY KEY (state, code)
);

CREATE TABLE IF NOT EXISTS channels (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    frequency REAL UNIQUE,
    license TEXT,
    type TEXT,
    tone TEXT,
    ctcssHz REAL,
    alphaTag TEXT,
    description TEXT,
    mode TEXT,
    tag TEXT,
    lat REAL,
    lon REAL,
    range REAL,
    avoid INTEGER DEFAULT 0,
    dmrSlot INTEGER,
    dmrColorCode INTEGER,
    dmrTalkgroup INTEGER,
    sdrDeviceId TEXT,
    receiver TEXT,               -- 'DM1701' | 'SDR'; NULL means SDR
    city TEXT,
    state TEXT,
    bandwidth TEXT,
    p25Demodulation TEXT,
    p25Phase INTEGER,            -- 2 = Phase 2 (TDMA); NULL means Phase 1
    p25Slot INTEGER,
    p25Wacn TEXT,
    p25SystemId TEXT,
    p25Trunking INTEGER DEFAULT 0, -- a trunked system's control channel, whose calls are followed
    p25Talkgroups TEXT,          -- the only talkgroups to follow, comma separated; NULL means all
    encryptionKeys TEXT
);

-- One row per RTL-SDR dongle OpenScanner has seen. The id is stable across replugs: the
-- dongle's serial when it is unique among the attached devices, otherwise its USB index.
CREATE TABLE IF NOT EXISTS sdr_devices (
    id TEXT PRIMARY KEY,
    label TEXT NOT NULL DEFAULT '',
    serial TEXT NOT NULL DEFAULT '',
    product TEXT NOT NULL DEFAULT '',
    enabled INTEGER NOT NULL DEFAULT 1,
    ppm REAL NOT NULL DEFAULT 0,
    gainAnalog REAL NOT NULL DEFAULT 0,
    gainDigital REAL NOT NULL DEFAULT 0,
    gainMixed REAL NOT NULL DEFAULT 0,
    sortOrder INTEGER NOT NULL DEFAULT 0
);

-- AI analysis of a transmission's transcript (remote WhisperServer /transmission).
-- One row per analyzed transmission; routine chatter is stored with isIncident = 0
-- so it is never re-sent. lat/lon are the incident location, not the receiver's.
CREATE TABLE IF NOT EXISTS transmission_insights (
    transmissionId TEXT PRIMARY KEY,
    analyzedAt TEXT NOT NULL,
    isIncident INTEGER NOT NULL DEFAULT 0,
    callType TEXT,
    service TEXT,
    summary TEXT,
    incidentStatus TEXT,
    address TEXT,
    placeName TEXT,
    crossStreet TEXT,
    city TEXT,
    state TEXT,
    matchedAddress TEXT,
    lat REAL,
    lon REAL,
    -- Groups transmissions about the same incident (linked by the AI server, or the same place
    -- close in time); the transmission id of the call that started the group.
    incidentId TEXT,
    -- The earlier call this one continues, from /v2/transmission (one of the history ids sent).
    relatedCallId TEXT
);

CREATE INDEX IF NOT EXISTS idx_insights_calltype ON transmission_insights(callType);

-- AI summaries of whole incidents (/v2/incident/summary), one row per incidentId.
-- units and timeline are JSON arrays.
CREATE TABLE IF NOT EXISTS incident_summaries (
    incidentId TEXT PRIMARY KEY,
    headline TEXT,
    summary TEXT,
    callType TEXT,
    status TEXT,
    units TEXT,
    timeline TEXT,
    omitted INTEGER NOT NULL DEFAULT 0,
    callCount INTEGER NOT NULL DEFAULT 0,
    updatedAt TEXT NOT NULL
);

-- What each call said about fire and EMS units (/v2/unit-status). The latest row of a unit is where
-- it is now; incidentId is the incident it was on, NULL when that is not known.
CREATE TABLE IF NOT EXISTS unit_statuses (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    transmissionId TEXT NOT NULL,
    alphaTag TEXT NOT NULL,
    frequency REAL NOT NULL,
    unit TEXT NOT NULL,
    status TEXT NOT NULL,        -- dispatched, en_route, on_scene, transporting, at_hospital, available
    incidentId TEXT,
    timestamp TEXT NOT NULL
);

CREATE INDEX IF NOT EXISTS idx_unit_statuses_channel ON unit_statuses(alphaTag, timestamp);
CREATE INDEX IF NOT EXISTS idx_unit_statuses_incident ON unit_statuses(incidentId);
CREATE INDEX IF NOT EXISTS idx_unit_statuses_call ON unit_statuses(transmissionId);

-- Retain the original table name so upgrades keep existing P25 reports.
CREATE TABLE IF NOT EXISTS p25_data (
    protocol TEXT NOT NULL DEFAULT 'P25',
    colorCode INTEGER,
    slot INTEGER,
    id INTEGER PRIMARY KEY,
    received TEXT NOT NULL,
    frequency REAL NOT NULL,
    alphaTag TEXT NOT NULL,
    nac TEXT NOT NULL,
    kind TEXT NOT NULL,
    detail TEXT NOT NULL,
    unitId INTEGER,
    direction TEXT,
    lat REAL,
    lon REAL
);
