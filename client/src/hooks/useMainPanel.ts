import { browserChoice } from '../lib/browserChoice';

/** What the dashboard's main panel lists in this browser: calls, incidents, or both. Without AI analysis it is always calls. */
export type MainPanel = 'calls' | 'split' | 'incidents';

export const useMainPanel = browserChoice<MainPanel>('dashboardMainPanel', ['calls', 'split', 'incidents']);
