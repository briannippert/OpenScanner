import { defineConfig, devices } from '@playwright/test';

/**
 * Read environment variables from file.
 * https://github.com/motdotla/dotenv
 */
// import dotenv from 'dotenv';
// dotenv.config({ path: path.resolve(__dirname, '.env') });

// The tests run against built pages: the dev server sends every module separately, which made each page
// load slow enough for tests to time out. Neither port is the dev server's, so one left running is never
// tested by mistake.
const serve = (mode: 'development' | 'production', port: number) => {
  const out = `node_modules/.e2e-${mode}`;
  return {
    command: `npx vite build --mode ${mode} --outDir ${out} --emptyOutDir && npx vite preview --outDir ${out} --port ${port} --strictPort`,
    url: `http://localhost:${port}`,
    env: { NODE_ENV: mode },
    reuseExistingServer: false,
    timeout: 120_000,
  };
};
const TEST_PORT = 4173;
const PERFORMANCE_PORT = 4174;

/**
 * See https://playwright.dev/docs/test-configuration.
 */
export default defineConfig({
  testDir: './e2e',
  /* Run tests in files in parallel */
  fullyParallel: true,
  /* Fail the build on CI if you accidentally left test.only in the source code. */
  forbidOnly: !!process.env.CI,
  /* Retry on CI only */
  retries: process.env.CI ? 2 : 0,
  /* More than two starve each other on a CI runner, and tests time out. */
  workers: process.env.CI ? 2 : undefined,
  /* Reporter to use. See https://playwright.dev/docs/test-reporters */
  reporter: [['html', { open: 'never' }]],
  /* Shared settings for all the projects below. See https://playwright.dev/docs/api/class-testoptions. */
  use: {
    /* Base URL to use in actions like `await page.goto('/')`. */
    baseURL: `http://localhost:${TEST_PORT}`,

    /* Collect trace when retrying the failed test. See https://playwright.dev/docs/trace-viewer */
    trace: 'on-first-retry',
  },

  /* Configure projects for major browsers */
  projects: [
    {
      name: 'chromium',
      testIgnore: 'performance.spec.ts',
      use: { ...devices['Desktop Chrome'] },
    },
    {
      name: 'performance',
      testMatch: 'performance.spec.ts',
      use: { ...devices['Desktop Chrome'], baseURL: `http://localhost:${PERFORMANCE_PORT}` },
    },
    // {
    //   name: 'firefox',
    //   use: { ...devices['Desktop Firefox'] },
    // },
    // {
    //   name: 'webkit',
    //   use: { ...devices['Desktop Safari'] },
    // },
  ],

  /* Production leaves out the icon names many tests find buttons by, but the performance budgets need the
     code that ships. */
  webServer: [serve('development', TEST_PORT), serve('production', PERFORMANCE_PORT)],
});
