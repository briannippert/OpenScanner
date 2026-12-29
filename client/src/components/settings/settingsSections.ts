/**
 * The pages of the Settings dialog. A module of its own so the app can name a page
 * (to open Settings on it) without pulling the code-split Settings chunk into the main bundle.
 */
export type SettingsSection =
  | 'transcription'
  | 'audio'
  | 'radios'
  | 'notifications'
  | 'calls'
  | 'storage'
  | 'display'
  | 'update'
  | 'diagnostics'
  | 'power';

export const SETTINGS_PAGES: Record<SettingsSection, string> = {
  audio: 'Audio',
  transcription: 'Transcription',
  radios: 'SDR Tuning',
  notifications: 'Notifications',
  calls: 'Call Information',
  storage: 'Recordings & Storage',
  display: 'Display',
  update: 'Software Update',
  diagnostics: 'Diagnostics',
  power: 'Power',
};

/** The setting to scroll to and mark. A new object each time, so asking twice points it out twice. */
export interface SettingsFocus { setting: string }

/** What the command palette finds. A `setting` is the label of its row in Settings; without one the entry is the page. */
export const SETTINGS_INDEX: { section: SettingsSection; setting?: string; keywords: string; /** Shown only while AI call analysis is on. */ ai?: boolean }[] = [
  { section: 'audio', keywords: 'sound' },
  { section: 'audio', setting: 'Stereo layout', keywords: 'left right ear split speakers' },
  { section: 'audio', setting: 'NFM noise reduction', keywords: 'static hiss filter' },
  { section: 'transcription', keywords: 'whisper speech text' },
  { section: 'transcription', setting: 'AI Transcription', keywords: 'whisper speech text enable' },
  { section: 'transcription', setting: 'Backend', keywords: 'local remote server whisper' },
  { section: 'transcription', setting: 'Model', keywords: 'whisper accuracy' },
  { section: 'transcription', setting: 'Transcription Threads', keywords: 'cpu speed' },
  { section: 'transcription', setting: 'Transcription Timeout', keywords: 'seconds' },
  { section: 'transcription', setting: 'Main server URL', keywords: 'remote whisper ai address' },
  { section: 'transcription', setting: 'Extra AI servers', keywords: 'remote whisper multiple load balance round robin backup' },
  { section: 'transcription', setting: 'AI call analysis', keywords: 'incidents map report summary' },
  { section: 'transcription', setting: 'History calls', keywords: 'ai context' },
  { section: 'transcription', setting: 'Analyze history', keywords: 'ai backfill older calls' },
  { section: 'radios', keywords: 'rtl-sdr radios dongle receiver' },
  { section: 'radios', setting: 'Tuner Gain', keywords: 'sdr rf db sensitivity' },
  { section: 'radios', setting: 'Frequency Correction', keywords: 'sdr ppm offset drift' },
  { section: 'notifications', keywords: 'alerts push' },
  { section: 'notifications', setting: 'Push tone-outs via ntfy', keywords: 'alerts phone fire' },
  { section: 'notifications', setting: 'Server URL', keywords: 'ntfy address' },
  { section: 'notifications', setting: 'Topic', keywords: 'ntfy' },
  { section: 'notifications', setting: 'OpenScanner Address', keywords: 'ntfy link url' },
  { section: 'notifications', setting: 'Access Token', keywords: 'ntfy password' },
  { section: 'calls', keywords: '' },
  { section: 'calls', setting: 'Default 10-code state', keywords: 'ten codes' },
  { section: 'calls', setting: 'Calls in the list', keywords: 'length rows recent history' },
  { section: 'calls', setting: '10-code meanings', keywords: 'ten codes edit' },
  { section: 'calls', setting: 'PowerDMS department', keywords: 'police log' },
  { section: 'storage', keywords: 'disk space delete all recordings database' },
  { section: 'storage', setting: 'Download transcripts', keywords: 'export csv' },
  { section: 'storage', setting: 'Download recordings', keywords: 'export zip audio backup' },
  { section: 'display', keywords: 'appearance' },
  { section: 'display', setting: 'Dashboard layout', keywords: 'ops classic view' },
  { section: 'display', setting: 'Main panel', keywords: 'dashboard incidents calls split cad', ai: true },
  { section: 'display', setting: 'Hide incomplete radio ID trails', keywords: 'src unit' },
  { section: 'diagnostics', keywords: 'debug logs support' },
  { section: 'diagnostics', setting: 'P25 Data', keywords: 'packets gps' },
  { section: 'diagnostics', setting: 'DMR Data', keywords: 'packets gps' },
  { section: 'power', keywords: 'restart shutdown' },
  { section: 'power', setting: 'Reboot', keywords: 'restart' },
  { section: 'power', setting: 'Uptime', keywords: 'running since' },
];
