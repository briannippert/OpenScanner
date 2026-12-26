import { browserChoice } from '../lib/browserChoice';

/** Which dashboard layout this browser shows: the dense three-column "ops" view or the original "classic" one. */
export type DashboardLayout = 'ops' | 'classic';

export const useDashboardLayout = browserChoice<DashboardLayout>('dashboardLayout', ['ops', 'classic']);
