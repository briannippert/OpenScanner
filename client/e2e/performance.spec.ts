/**
 * Guards against the page doing more work than it needs to.
 *
 * Counts instead of times: how many JavaScript functions run for one scanner update is the same on a
 * laptop and on a busy CI machine, while milliseconds are not. The budgets sit well above today's
 * figures (printed by each test), so ordinary changes pass and a component that starts redrawing on
 * every update doesn't. If a new feature needs more, raise the budget in the same change.
 */
import { gzipSync } from 'node:zlib';
import { expect, type CDPSession, type Page } from '@playwright/test';
import { channels as demoChannels, scannerState, test } from '../screenshots/demo';

const CHANNELS = 40;
const UPDATES = 50;

const channels = Array.from({ length: CHANNELS }, (_, i) => ({
  ...demoChannels[0], id: 1000 + i, frequency: 150 + i / 40, alphaTag: `Channel ${i}`, groupId: null,
}));

type Update = { type: string; payload: object };

/** A wideband scan with every channel idle but for the ones named, each at a slightly different level every time. */
const update = (n: number, active: number[] = []): Update => ({
  type: 'STATE_UPDATE',
  payload: {
    ...scannerState, status: active.length ? 'RECEIVING' : 'SCANNING', signalStrength: n % 7, currentFrequency: null, currentChannel: null,
    parallelChannels: channels.map((channel, i) => ({
      channelId: channel.id, isActive: active.includes(i), signalStrength: active.includes(i) ? -20 - (n % 5) * 3 : -55 + (n % 9) / 10,
      isRecording: active.includes(i),
    })),
  },
});

async function open(page: Page) {
  await page.route(/\/api\/channels$/, r => r.fulfill({ json: channels }));
  await page.addInitScript(() => {
    const Demo = window.WebSocket;
    const w = window as unknown as { WebSocket: unknown; control?: WebSocket };
    w.WebSocket = class extends Demo {
      constructor(url: string) { super(url); if (url.includes('/ws/control')) w.control = this; }
    };
  });
  await page.goto('/');
  await expect(page.getByTestId('ops-channel')).toHaveCount(CHANNELS);
  // The dialogs' code is fetched once the page is idle; let that finish.
  await page.waitForLoadState('networkidle');
}

/** Feed messages in one at a time, letting the page draw after each. */
const send = (page: Page, messages: Update[]) => page.evaluate(async list => {
  const control = (window as unknown as { control: WebSocket }).control;
  for (const m of list) {
    control.onmessage!(new MessageEvent('message', { data: JSON.stringify(m) }));
    await new Promise<void>(done => { const c = new MessageChannel(); c.port1.onmessage = () => done(); c.port2.postMessage(0); });
  }
}, messages);

/** Function calls in the app's own code per message. */
async function callsPerMessage(page: Page, messages: Update[]) {
  const cdp: CDPSession = await page.context().newCDPSession(page);
  await cdp.send('Profiler.enable');
  await cdp.send('Profiler.startPreciseCoverage', { callCount: true, detailed: false });
  await cdp.send('Profiler.takePreciseCoverage'); // resets the counts
  await send(page, messages);
  const { result } = await cdp.send('Profiler.takePreciseCoverage');
  await cdp.detach();
  const calls = result.filter(s => s.url.includes('/assets/')).flatMap(s => s.functions).reduce((sum, f) => sum + f.ranges[0].count, 0);
  return Math.round(calls / messages.length);
}

const report = (what: string, value: number, budget: number) => {
  test.info().annotations.push({ type: 'performance', description: `${what}: ${value} (budget ${budget})` });
  console.log(`${what}: ${value} (budget ${budget})`);
  expect(value, what).toBeLessThan(budget);
};

const range = (from: number) => Array.from({ length: UPDATES }, (_, i) => from + i);

test('an idle scan leaves the page mostly alone', async ({ page }) => {
  await open(page);
  await send(page, range(0).map(n => update(n)));
  report('Function calls per idle update', await callsPerMessage(page, range(50).map(n => update(n))), 25_000);
});

test('a live call redraws its own channel, not the whole list', async ({ page }) => {
  await open(page);
  await send(page, range(0).map(n => update(n, [3])));
  report('Function calls per update during a call', await callsPerMessage(page, range(50).map(n => update(n, [3]))), 50_000);
});

test('a finished call is added without redrawing the others', async ({ page }) => {
  await open(page);
  const call = (n: number): Update => ({ type: 'NEW_LOG', payload: {
    id: `perf-${n}`, timestamp: '2026-12-04T14:32:00Z', frequency: channels[n % CHANNELS].frequency, alphaTag: channels[n % CHANNELS].alphaTag,
    description: '', filename: `perf-${n}.mp3`, duration: 3, transcription: `Call number ${n}`,
  } });
  await send(page, range(0).map(call));
  report('Function calls per new call', await callsPerMessage(page, range(50).map(call)), 100_000);
});

test('the code needed to show the page stays small', async ({ page, request }) => {
  await page.goto('/');
  const urls = await page.locator('script[src], link[rel="modulepreload"]').evaluateAll(list =>
    list.map(e => (e as HTMLScriptElement).src || (e as HTMLLinkElement).href));
  let bytes = 0;
  for (const url of new Set(urls)) bytes += gzipSync(await (await request.get(url)).body()).length;
  report('Startup JavaScript in KB, compressed', Math.round(bytes / 1024), 350);
});
