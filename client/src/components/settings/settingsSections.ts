/**
 * The pages of the Settings dialog. A module of its own so the app can name a page
 * (to open Settings on it) without pulling the code-split Settings chunk into the main bundle.
 */
export type SettingsSection =
  | 'transcription'
  | 'audio'
  | 'radios'
  | 'notifications'
  | 'integrations'
  | 'storage'
  | 'display'
  | 'update'
  | 'diagnostics'
  | 'power';
