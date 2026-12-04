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
    baseURL: 'http://localhost:5173',
    timezoneId: 'America/New_York',
    locale: 'en-US',
    colorScheme: 'dark',
    serviceWorkers: 'block',
  },
  projects: [{ name: 'chromium', use: { ...devices['Desktop Chrome'] } }],
  webServer: {
    command: 'npm run dev',
    url: 'http://localhost:5173',
    reuseExistingServer: true,
  },
});
