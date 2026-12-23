/* eslint-disable react-hooks/rules-of-hooks */
/**
 * Made-up demo data for the documentation screenshots: a fictional county's
 * channels, calls and system state. Every API and WebSocket the screens touch
 * is mocked, so `npm run screenshots` needs no server, SDR or real call data.
 */
import { test as base, type Page } from '@playwright/test';

/** The demo's "now", so the clock, relative times and charts come out the same on every run. */
const NOW = new Date('2026-12-04T14:32:10Z');
const ago = (min: number) => new Date(NOW.getTime() - min * 60_000).toISOString();

const ch = (id: number, frequency: number, alphaTag: string, description: string, mode: string, tag: string, extra: object = {}) => ({
  id, frequency, alphaTag, description, mode, tag, license: '', type: 'B', tone: '', avoid: false,
  groupId: [1, 7].includes(id) ? 1 : [2, 3, 4].includes(id) ? 2 : null,
  highPriority: id === 1, ...extra,
});

export const channels = [
  ch(1, 155.0325, 'County PD Disp', 'Sheriff / police dispatch', 'P25', 'Law Dispatch'),
  ch(2, 154.4300, 'County Fire Disp', 'Fire dispatch and tone-outs', 'FM', 'Fire Dispatch'),
  ch(3, 154.2800, 'Fireground 1', 'Fire tactical', 'FM', 'Fire-Tac'),
  ch(4, 155.1600, 'EMS Ops', 'Ambulance operations', 'FM', 'EMS-Tac'),
  ch(5, 453.2125, 'Public Works', 'Highway / DPW', 'DMR', 'Public Works', { dmrSlot: 1, dmrColorCode: 1, dmrTalkgroup: 100 }),
  ch(6, 155.8875, 'Mutual Aid', 'Regional interop', 'P25', 'Interop'),
  ch(7, 460.4250, 'City PD', 'City police', 'P25', 'Law Dispatch'),
  ch(8, 151.1000, 'Schools Bus', 'School transportation', 'FM', 'Schools'),
];

const call = (id: string, min: number, chId: number, duration: number, transcription: string, extra: object = {}) => {
  const c = channels.find((x) => x.id === chId)!;
  return {
    id, timestamp: ago(min), frequency: c.frequency, alphaTag: c.alphaTag, description: c.description,
    duration, transcription, audio_path: `${id}.wav`, ...extra,
  };
};

const calls = [
  call('d01', 0.4, 1, 7.8, 'Unit 214, respond to 1180 Maple Avenue for a two-vehicle collision, no injuries reported.', { sourceID: '1214', targetID: '1',
    insight: { transmissionId: 'd01', analyzedAt: ago(0.3), isIncident: true, callType: 'traffic_collision', summary: 'Two-vehicle collision, no injuries', address: '1180 Maple Ave' } }),
  call('d02', 1.2, 2, 14.2, 'Station 3 and Medic 31, structure fire, 42 Orchard Lane, smoke showing from the second floor.', { detectedTone: 'Station 3',
    insight: { transmissionId: 'd02', analyzedAt: ago(1.1), isIncident: true, callType: 'fire', summary: 'Structure fire, smoke from second floor', address: '42 Orchard Ln' } }),
  call('d03', 2.5, 3, 5.1, 'Engine 31 on scene, two-story residential, establishing Orchard Command.'),
  call('d04', 3.9, 4, 6.3, 'Medic 31 en route, ETA six minutes.'),
  call('d05', 6.0, 1, 4.4, 'Unit 207, traffic stop Route 9 at Mill Road, Ohio plate.', { sourceID: '1207', targetID: '1' }),
  call('d06', 8.7, 5, 9.6, 'Plow 12 to base, Hill Road is clear, heading back to the yard.', { sourceID: '412', targetID: '100' }),
  call('d07', 11.3, 7, 3.2, 'City 4, I\'ll be out at the library on a follow-up.', { sourceID: '2004', targetID: '7' }),
  call('d08', 14.8, 1, 8.9, 'Any unit near the high school, report of a suspicious vehicle in the north lot.', { sourceID: '1', targetID: '1' }),
  call('d09', 19.1, 2, 11.0, 'Station 5, lift assist, 9 Birch Court, elderly male fallen, conscious and breathing.', { detectedTone: 'Station 5' }),
  call('d10', 23.5, 8, 4.0, 'Bus 17 running about ten minutes behind on the afternoon route.'),
  call('d11', 27.2, 6, 6.6, 'Mutual aid channel check, all agencies, loud and clear.', { sourceID: '9001', targetID: '6' }),
  call('d12', 31.9, 4, 5.7, 'Medic 32 clear of County General, available.'),
  call('d13', 38.4, 1, 3.8, 'Unit 214, 10-8.', { sourceID: '1214', targetID: '1' }),
  call('d14', 44.0, 7, 7.1, 'City 2, disturbance at the park pavilion, caller says it\'s a group of juveniles.', { sourceID: '2002', targetID: '7' }),
  call('d15', 49.6, 4, 8.2, 'Medic 31 transporting one, priority two, to County General.'),
  call('d16', 53.1, 2, 6.0, 'County Fire, Engine 31 requesting the utility company to the scene.'),
  call('d17', 57.8, 1, 5.5, 'Unit 221, can you swing by the Kroger lot, possible fender bender.', { sourceID: '1221', targetID: '1' }),
  call('d18', 62.4, 5, 4.1, 'Plow 7 fueling up, back out in fifteen.', { sourceID: '407', targetID: '100' }),
  call('d19', 68.0, 7, 6.9, 'City 3, alarm call at 220 Main Street, keyholder en route.', { sourceID: '2003', targetID: '7' }),
  call('d20', 74.5, 3, 4.8, 'Orchard Command, primary search complete, all clear.'),
  call('d21', 81.2, 1, 7.3, 'Unit 207, back in service, one written warning.', { sourceID: '1207', targetID: '1' }),
  call('d22', 88.9, 4, 3.6, 'Medic 32 to base, restocking, back in ten.'),
  call('d23', 96.3, 8, 5.2, 'Bus 4 is at the depot, all students dropped.'),
  call('d24', 104.0, 2, 9.1, 'County Fire, Station 3 units returning, Orchard Lane under control.'),
  call('d25', 112.7, 7, 4.4, 'City 1, coffee break at the station.', { sourceID: '2001', targetID: '7' }),
  call('d26', 121.5, 1, 6.2, 'All units, BOLO silver sedan, partial plate K-L-R, last seen Route 9 northbound.', { sourceID: '1', targetID: '1' }),
  call('d27', 133.0, 6, 5.0, 'County to State Patrol, requesting a unit at mile marker 14.', { sourceID: '9001', targetID: '6' }),
  call('d28', 141.8, 5, 3.9, 'Plow 12 starting the north loop.', { sourceID: '412', targetID: '100' }),
  call('d29', 150.2, 4, 7.7, 'Medic 31 on scene, patient refusal, back in service shortly.'),
  call('d30', 162.4, 1, 4.6, 'Unit 214, out at the high school for a walk-through.', { sourceID: '1214', targetID: '1' }),
];

const incident = (id: string, lat: number, lon: number, callType: string, service: string, summary: string, address: string, status: string) => {
  const c = calls.find((entry) => entry.id === id)!;
  return {
    ...c, lat, lon, callType, service, summary, address, incidentStatus: status,
    incidentId: id, matchedAddress: `${address}, Fictional County`,
  };
};

const mapCalls = [
  incident('d01', 41.003, -81.504, 'traffic_collision', 'police', 'Two-vehicle collision, no injuries', '1180 Maple Ave', 'Units on scene'),
  {
    ...incident('d02', 41.012, -81.494, 'fire', 'fire', 'Structure fire, smoke from second floor', '42 Orchard Ln', 'Active'),
    incidentSummary: {
      incidentId: 'd02', headline: 'Structure fire on Orchard Lane',
      summary: 'Station 3 and Medic 31 were dispatched to smoke showing from a house. Engine 31 established command.',
      callType: 'fire', status: 'Active', units: ['Engine 31', 'Medic 31'],
      timeline: [{ callId: 'd02', unit: 'Engine 31', event: 'Dispatched' }, { callId: 'd03', unit: 'Engine 31', event: 'Established command' }],
      omitted: 0, callCount: 2, updatedAt: ago(1),
    },
  },
  { ...incident('d03', 41.012, -81.494, 'fire', 'fire', 'Engine 31 established Orchard Command', '42 Orchard Ln', 'Active'), incidentId: 'd02' },
  incident('d09', 40.994, -81.510, 'medical', 'fire', 'Lift assist for elderly resident', '9 Birch Ct', 'Medic dispatched'),
  incident('d19', 41.007, -81.518, 'alarm', 'police', 'Alarm call, keyholder responding', '220 Main St', 'Investigation'),
];

const fireTones = [
  { id: 1, name: 'Station 3', frequencyA: 788.5, frequencyB: 1063.2 },
  { id: 2, name: 'Station 5', frequencyA: 669.9, frequencyB: 912.0 },
];

const events = [
  { id: 'e1', timestamp: ago(1.3), type: 'TONE_OUT', label: 'Station 3', frequency: 154.43, alphaTag: 'County Fire Disp', toneA: 788.5, toneB: 1063.2, transmissionId: 'd02' },
  { id: 'e2', timestamp: ago(19.2), type: 'TONE_OUT', label: 'Station 5', frequency: 154.43, alphaTag: 'County Fire Disp', toneA: 669.9, toneB: 912.0, transmissionId: 'd09' },
];

const aliases = [
  { id: 1, kind: 'SRC', value: '1214', name: 'Unit 214', alphaTag: 'County PD Disp', frequency: 155.0325 },
  { id: 2, kind: 'SRC', value: '1207', name: 'Unit 207', alphaTag: 'County PD Disp', frequency: 155.0325 },
  { id: 3, kind: 'TG', value: '1', name: 'County Dispatch', alphaTag: 'County PD Disp', frequency: 155.0325 },
  { id: 4, kind: 'SRC', value: '412', name: 'Plow 12', alphaTag: 'Public Works', frequency: 453.2125 },
];

const devices = [
  { id: 'SDR00001', label: 'Roof', product: 'RTL2838UHIDIR', serial: 'SDR00001', attached: true, enabled: true, role: 'FastScan', status: 'Fast-scanning 154.28–155.89 MHz', isHardwareConnected: true, gainClass: 'Mixed', gain: 32.8, centerFrequency: 155.08, frequencies: [154.28, 154.43, 155.0325, 155.16, 155.8875, 151.1] },
  { id: 'SDR00002', label: 'Attic', product: 'RTL2838UHIDIR', serial: 'SDR00002', attached: true, enabled: true, role: 'Hop', status: 'Hopping 2 channels', isHardwareConnected: true, gainClass: 'Digital', gain: 28.0, currentFrequency: 460.425, frequencies: [453.2125, 460.425] },
];

const parallel = (chId: number, active: boolean, strength: number, extra: object = {}) => ({
  channel: channels.find((c) => c.id === chId)!, isActive: active, signalStrength: strength, isRecording: active,
  deviceId: chId === 5 || chId === 7 ? 'SDR00002' : 'SDR00001', ...extra,
});

/** A busy moment: dispatch talking, the fireground active, everything else watched. */
export const scannerState = {
  status: 'RECEIVING',
  isHardwareConnected: true,
  deviceName: 'RTL2838UHIDIR',
  currentFrequency: 155.0325,
  currentChannel: channels[0],
  signalStrength: 78,
  currentSignalDb: -42.5,
  isAudioStreaming: true,
  squelch: -60,
  sourceID: '1214',
  targetID: '1',
  lastTranscription: calls[0].transcription,
  gps: { lat: 41.0, lon: -81.5, alt: 300, speed: 0, time: NOW.toISOString(), fix: 3, sats: 9, satsVisible: 12 },
  parallelChannels: [
    parallel(1, true, -21, { sourceID: '1214', targetID: '1', currentSignalDb: -21, snrDb: 27, quality: { checks: 100, errors: 2 } }),
    parallel(2, false, -85),
    parallel(3, true, -30),
    parallel(4, false, -85),
    parallel(5, false, -85),
    parallel(6, false, -85),
    parallel(7, false, -85),
    parallel(8, false, -85),
  ],
  devices,
};

const updateStatus = {
  state: 'available', currentVersion: '0.1.70', currentCommit: 'a6df5d8', channel: 'stable',
  latestTag: 'v0.1.71', latestName: 'OpenScanner 0.1.71', updateAvailable: true, log: [],
  releaseNotes: '- Settings: a list of pages on the left, with System Debug and Software Update folded in\n- Reboot the Pi from Settings\n- Radio aliases: search and an add-alias form',
  releaseUrl: 'https://github.com/briannippert/OpenScanner/releases', lastCheckedUtc: ago(12),
};

const settings = {
  EnableTranscription: 'true', TranscriptionBackend: 'local', TranscriptionModel: 'large-v3-turbo-q5_0',
  TranscriptionModelStatus: 'ready', TranscriptionThreads: '4', AiFeaturesEnabled: 'false',
  SdrGain: '0', SdrPpm: '0', NtfyEnabled: 'true', NtfyServerUrl: 'https://ntfy.sh', NtfyTopic: 'county-fire-tones', NtfyToken: '',
};

export const radios = {
  mode: 'auto',
  devices: [
    { id: 'SDR00001', label: 'Roof', serial: 'SDR00001', product: 'RTL2838UHIDIR', attached: true, index: 0, serialIsUnique: true, enabled: true, ppm: 1, gainAnalog: 0, gainDigital: 0, gainMixed: 32.8, role: 'FastScan' },
    { id: 'SDR00002', label: 'Attic', serial: 'SDR00002', product: 'RTL2838UHIDIR', attached: true, index: 1, serialIsUnique: true, enabled: true, ppm: -2, gainAnalog: 0, gainDigital: 28, gainMixed: 0, role: 'Hop' },
  ],
  plan: {
    totalChannels: 8, fastScanned: 6, scanned: 8, autoPlacedChannelIds: [], unscannedChannelIds: [],
    devices: [
      { deviceId: 'SDR00001', label: 'Roof', role: 'FastScan', gainClass: 'Mixed', gain: 32.8, centerFrequency: 155.08, spanMHz: 2.4, frequencies: devices[0].frequencies, channelIds: [1, 2, 3, 4, 6, 8] },
      { deviceId: 'SDR00002', label: 'Attic', role: 'Hop', gainClass: 'Digital', gain: 28, spanMHz: 0, frequencies: devices[1].frequencies, channelIds: [5, 7] },
    ],
  },
  warnings: [],
};

const diagnostics = {
  uptime: '6d 04:12:37',
  scanner: { status: 'RECEIVING', hardwareConnected: true, frequency: 155.0325, signalDb: -42.5, signalStrength: 78, gain: 32.8, squelch: -60, audioStreaming: true },
  gps: { gpsdConnected: true, secondsSinceFix: 1, location: { lat: 41.0, lon: -81.5, alt: 300, speed: 0, time: NOW.toISOString(), fix: 3, sats: 9, satsVisible: 12, hdop: 0.9 } },
  database: { totalRecordings: 48213, transcribed: 47980, pending: 2, oldestUtc: '2026-03-02T09:14:00Z', newestUtc: ago(0.4) },
  connections: { controlClients: 3, audioClients: 2 },
  recording: { activeCount: 2, activeIds: ['d01', 'd03'] },
  radio: { restartCount: 0, throughputKbps: 4096.0 },
  cleanup: { lastRunUtc: ago(55), lastFreeBytes: 41_300_000_000, totalPurged: 0 },
  transcriptionModelStatus: 'ready',
};

const services = {
  services: [
    { name: 'openscanner', state: 'active', detail: 'running' },
    { name: 'gpsd', state: 'active', detail: 'running' },
    { name: 'avahi-daemon', state: 'active', detail: 'running' },
  ],
  ports: [
    { protocol: 'tcp', port: 80, process: 'OpenScanner.Server' },
    { protocol: 'tcp', port: 2947, process: 'gpsd' },
  ],
};

const logs = [
  'info: Radio[0] Fast-scanning 154.28-155.89 MHz on Roof (SDR00001)',
  'info: Radio[1] Hopping 2 channels on Attic (SDR00002)',
  'info: Transcription worker ready (large-v3-turbo-q5_0, 4 threads)',
  'info: Recording started 154.4300 County Fire Disp',
  'info: Tone-out detected: Station 3 (788.5 / 1063.2 Hz)',
  'info: ntfy: sent Station 3 tone-out',
  'info: Recording finished 154.4300 (14.2 s)',
  'info: Transcribed d02 in 1.9 s',
  'info: Recording started 155.0325 County PD Disp',
].map((l, i) => `${new Date(NOW.getTime() - (9 - i) * 41_000).toISOString()} ${l}`).join('\n');

/** Hourly counts for the last `days`, shaped like a real week: quiet nights, busy afternoons. */
function activity(days: number) {
  const out: { hour: string; count: number }[] = [];
  const end = new Date(NOW); end.setUTCMinutes(0, 0, 0);
  for (let h = days * 24 - 1; h >= 0; h--) {
    const t = new Date(end.getTime() - h * 3_600_000);
    const local = (t.getUTCHours() + 19) % 24; // UTC-5
    const day = Math.sin(((local - 9) / 24) * Math.PI * 2) * 0.5 + 0.5;
    const jitter = ((h * 7919) % 13) / 13;
    out.push({ hour: t.toISOString(), count: Math.round(4 + day * 38 + jitter * 9) });
  }
  return out;
}

function stats(days: number) {
  const scale = days / 7;
  const n = (x: number) => Math.round(x * scale);
  const to = new Date(NOW);
  const from = new Date(NOW.getTime() - days * 86_400_000);
  const current = activity(days).map(({ hour, count }) => ({ hour, count, airtimeSeconds: count * 7.2 }));
  // The window before, a little quieter, shifted back by the window's length.
  const previous = current.map(({ hour, count }, i) => {
    const c = Math.round(count * (0.82 + ((i * 31) % 9) / 40));
    return { hour: new Date(Date.parse(hour) - days * 86_400_000).toISOString(), count: c, airtimeSeconds: c * 7 };
  });
  const shares: [string, number, number][] = [['County PD Disp', 155.0325, 0.36], ['County Fire Disp', 154.43, 0.2], ['City PD', 460.425, 0.155], ['EMS Ops', 155.16, 0.114], ['Fireground 1', 154.28, 0.07]];
  return {
    days,
    from: from.toISOString(),
    to: to.toISOString(),
    summary: {
      transmissions: n(4120), airtimeSeconds: n(29_870), longestSeconds: 94, transcribed: n(4093), toneOuts: n(37), emergencies: n(2),
      activeChannels: 8, activeTalkgroups: 4, activeRadios: 23, incidents: n(64),
    },
    previous: {
      transmissions: n(3790), airtimeSeconds: n(27_100), longestSeconds: 81, transcribed: n(3700), toneOuts: n(41), emergencies: 0,
      activeChannels: 8, activeTalkgroups: 4, activeRadios: 21, incidents: n(58),
    },
    series: current,
    previousSeries: previous,
    channelSeries: shares.flatMap(([alphaTag, frequency, share], k) => current.map(({ hour, count }, i) => ({
      alphaTag, frequency, hour, count: Math.max(0, Math.round(count * share * (0.7 + (((i + k * 5) * 13) % 11) / 18))),
    }))),
    durations: [[0, 5, 1310], [5, 15, 1640], [15, 30, 760], [30, 60, 310], [60, 120, 84], [120, null, 16]]
      .map(([minSeconds, maxSeconds, count]) => ({ minSeconds, maxSeconds, count: n(count as number) })),
    services: [{ name: 'police', count: n(1210) }, { name: 'fire', count: n(640) }, { name: 'ems', count: n(410) }],
    callTypes: [['traffic_stop', 18], ['medical', 14], ['traffic_collision', 9], ['alarm', 7], ['suspicious_activity', 6], ['fire', 4]]
      .map(([name, count]) => ({ name, count: n(count as number) })),
    channels: [
      ['County PD Disp', 155.0325, 1480], ['County Fire Disp', 154.43, 820], ['City PD', 460.425, 640], ['EMS Ops', 155.16, 470],
      ['Fireground 1', 154.28, 290], ['Public Works', 453.2125, 240], ['Schools Bus', 151.1, 120], ['Mutual Aid', 155.8875, 60],
    ].map(([alphaTag, frequency, count]) => ({ alphaTag, frequency, count: n(count as number), airtimeSeconds: n((count as number) * 7.2) })),
    talkgroups: [
      ['County PD Disp', 155.0325, '1', 1480], ['City PD', 460.425, '7', 640], ['Public Works', 453.2125, '100', 240], ['Mutual Aid', 155.8875, '6', 60],
    ].map(([alphaTag, frequency, id, count]) => ({ alphaTag, frequency, id, count: n(count as number), airtimeSeconds: n((count as number) * 6.8) })),
    sources: [
      ['County PD Disp', 155.0325, '1', 610], ['County PD Disp', 155.0325, '1214', 212], ['County PD Disp', 155.0325, '1207', 174],
      ['City PD', 460.425, '2004', 133], ['City PD', 460.425, '2002', 120], ['Public Works', 453.2125, '412', 88],
    ].map(([alphaTag, frequency, id, count]) => ({ alphaTag, frequency, id, count: n(count as number), airtimeSeconds: n((count as number) * 6.1) })),
    tones: [{ name: 'Station 3', count: n(21) }, { name: 'Station 5', count: n(16) }],
  };
}

/** Mock every endpoint the documented screens call. Patterns match :5173 and :5212 alike. */
async function mockApi(page: Page) {
  const json = (pattern: RegExp, body: unknown | ((url: URL) => unknown)) =>
    page.route(pattern, (route) => {
      const url = new URL(route.request().url());
      return route.fulfill({ json: typeof body === 'function' ? (body as (u: URL) => unknown)(url) : body });
    });

  // Anything not listed below fails, so a screen shows its empty state rather than hanging.
  await page.route(/\/api\//, (route) => route.fulfill({ status: 404, body: '' }));

  await json(/\/api\/scan-groups$/, [
    { id: 1, name: 'Law enforcement', avoid: false },
    { id: 2, name: 'Fire and EMS', avoid: false },
  ]);
  await json(/\/api\/channels(\?.*)?$/, channels);
  await json(/\/api\/firetones(\?.*)?$/, fireTones);
  await json(/\/api\/history(\?.*)?$/, calls);
  await json(/\/api\/events(\?.*)?$/, events);
  await json(/\/api\/aliases(\?.*)?$/, aliases);
  await json(/\/api\/transmissions(\?.*)?$/, (url) => {
    const ids = url.searchParams.get('ids');
    if (ids) return calls.filter((c) => ids.split(',').includes(c.id));
    const q = url.searchParams.get('q')?.toLowerCase();
    const matching = q ? calls.filter((c) => `${c.transcription} ${c.description} ${c.alphaTag} ${c.frequency}`.toLowerCase().includes(q)) : calls;
    return { items: matching.slice(0, Number(url.searchParams.get('limit') ?? 50)), nextCursor: null };
  });
  await json(/\/api\/history\/years/, ['2026']);
  await json(/\/api\/history\/activity/, (url) => activity(Number(url.searchParams.get('days') ?? 7)));
  await json(/\/api\/history\/stats/, (url) => stats(Number(url.searchParams.get('days') ?? 7)));
  await json(/\/api\/powerdms\/config/, {});
  await json(/\/api\/ai\/capabilities/, { supported: true, enabled: true });
  await json(/\/api\/ai\/calls(\?.*)?$/, mapCalls);
  await json(/\/api\/ai\/incidents(\?.*)?$/, mapCalls);
  await json(/\/api\/update\/status/, updateStatus);
  await json(/\/api\/settings(\?.*)?$/, settings);
  await json(/\/api\/radios(\?.*)?$/, radios);
  await json(/\/api\/system\/info/, { Version: '0.1.70', Commit: 'a6df5d8', CpuCores: '4' });
  // Stats move a little on every poll, so the Diagnostics graphs have a shape.
  let poll = 0;
  await json(/\/api\/system\/stats/, () => {
    const i = poll++;
    const cpu = 22 + 14 * Math.sin(i / 6) + ((i * 37) % 11);
    const mem = 40 + 3 * Math.sin(i / 17);
    return {
      cpuPercent: cpu, memPercent: mem, memUsedMb: Math.round(4096 * mem / 100), memTotalMb: 4096,
      tempCelsius: 50 + cpu / 8, transcription: { queued: 1, workers: 1 },
    };
  });
  await json(/\/api\/system\/services/, services);
  await json(/\/api\/system\/diagnostics/, diagnostics);
  await json(/\/api\/system\/storage/, { recordingsBytes: 18_400_000_000, recordingsCount: 48213, databaseBytes: 92_000_000, diskFreeBytes: 41_300_000_000, diskTotalBytes: 63_800_000_000 });
  await json(/\/api\/system\/power/, { canReboot: true, reason: null, rebootPending: false, uptimeSeconds: 6 * 86_400 + 4 * 3600 + 12 * 60 });
  await json(/\/api\/transcription\/backfill(\?.*)?$/, { running: false, total: 0, processed: 0, succeeded: 0, failed: 0 });
  await json(/\/api\/ai\/backfill(\?.*)?$/, { running: false, total: 0, processed: 0, succeeded: 0, failed: 0 });
  await page.route(/\/api\/system\/logs/, (route) => route.fulfill({ contentType: 'text/plain', body: logs }));
}

/** Replace WebSocket: /ws/control sends the busy scanner state once open; /ws/audio stays silent. */
async function mockSockets(page: Page) {
  await page.addInitScript((state) => {
    class DemoSocket extends EventTarget {
      static readonly CONNECTING = 0; static readonly OPEN = 1; static readonly CLOSING = 2; static readonly CLOSED = 3;
      readyState = 1;
      binaryType = 'blob';
      url: string;
      onopen: ((ev: Event) => void) | null = null;
      onmessage: ((ev: MessageEvent) => void) | null = null;
      onclose: ((ev: CloseEvent) => void) | null = null;
      onerror: ((ev: Event) => void) | null = null;
      constructor(url: string) {
        super();
        this.url = url;
        setTimeout(() => {
          const open = new Event('open');
          this.onopen?.(open); this.dispatchEvent(open);
          if (url.includes('/ws/control')) {
            const msg = new MessageEvent('message', { data: JSON.stringify({ type: 'STATE_UPDATE', payload: state }) });
            this.onmessage?.(msg); this.dispatchEvent(msg);
          }
        }, 50);
      }
      send() {}
      close() { this.readyState = 3; }
    }
    (window as unknown as { WebSocket: unknown }).WebSocket = DemoSocket;
  }, scannerState);
}

export const test = base.extend({
  page: async ({ page }, use) => {
    await page.clock.install({ time: NOW }); // starts at NOW, then runs normally
    await mockSockets(page);
    await mockApi(page);
    await use(page);
  },
});
