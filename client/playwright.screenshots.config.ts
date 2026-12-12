import { defineConfig, devices } from '@playwright/test';

/**
 * Regenerates the README and docs screenshots from made-up demo data:
 * `npm run screenshots`. See screenshots/demo.ts for the data.
 */
export default defineConfig({
  testDir: './screenshots',
  workers: 1,
  reporter: 'list',
  use: {
    baseURL: 'http://localhost:15371',
    timezoneId: 'America/New_York',
    locale: 'en-US',
    colorScheme: 'dark',
    serviceWorkers: 'block',
  },
  projects: [{ name: 'chromium', use: { ...devices['Desktop Chrome'] } }],
  webServer: {
    command: 'npm run dev -- --port 15371 --strictPort',
    url: 'http://localhost:15371',
    reuseExistingServer: false,
  },
});
