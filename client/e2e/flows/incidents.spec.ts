import type { Page } from '@playwright/test';
import { test, expect } from '../fixtures';

const ago = (minutes: number) => new Date(Date.now() - minutes * 60_000).toISOString();
const summary = {
  incidentId: 'med', headline: 'Fall at 5 Elm St', summary: 'Patient fell on the stairs.', callType: 'medical', status: 'on_scene',
  units: ['Rescue 2'], unitStatuses: [{ unit: 'Rescue 2', status: 'on_scene', since: ago(3) }],
  timeline: [{ callId: 'm2', unit: 'Rescue 2', event: 'On scene' }], omitted: 0, callCount: 2, updatedAt: ago(1),
};
const base = { frequency: 156, alphaTag: 'Fire Dispatch', duration: 3 };
const calls = [
  { ...base, id: 'm2', timestamp: ago(3), transcription: 'Rescue 2 on scene', audio_path: 'm2.wav', callType: 'medical', incidentId: 'med', incidentSummary: summary },
  { ...base, id: 'm1', timestamp: ago(6), transcription: 'Respond to 5 Elm Street', audio_path: 'm1.wav', callType: 'medical', matchedAddress: '5 ELM ST, SALEM, NH, 03079', incidentId: 'med', incidentSummary: summary },
  { ...base, id: 'quiet', timestamp: ago(90), callType: 'theft', summary: 'Stolen bicycle', address: '9 Oak St', incidentId: 'quiet' },
];

async function openBoard(page: Page) {
  await page.route('**/api/ai/capabilities*', r => r.fulfill({ json: { enabled: true, supported: true } }));
  await page.route('**/api/ai/incidents*', r => r.fulfill({ json: calls }));
  await page.goto('/');
  if (page.viewportSize()!.width < 600) {
    await page.getByRole('button', { name: 'More actions' }).click();
    await page.getByRole('menuitem', { name: 'Incidents' }).click();
  } else await page.getByRole('button', { name: 'Incidents' }).click();
  await expect(page).toHaveURL(/\/incidents$/);
  await expect(page.getByText('1 active · 2 in 24 h')).toBeVisible();
}

const send = (page: Page, message: unknown) => page.evaluate(m => {
  const sockets = (window as unknown as { mockWebSockets: { url: string; onmessage?: (e: MessageEvent) => void }[] }).mockWebSockets;
  for (const s of sockets) if (s.url.includes('state=none')) s.onmessage?.(new MessageEvent('message', { data: JSON.stringify(m) }));
}, message);

test('the incident board follows live calls, filters, and opens an incident by key', async ({ page }) => {
  await openBoard(page);
  const rows = page.getByRole('row').filter({ hasNot: page.getByRole('columnheader') });
  await expect(rows).toHaveCount(2);
  await expect(rows.first()).toContainText('5 ELM ST');
  await expect(rows.first()).toContainText('Fire Dispatch');
  await expect(rows.first()).toContainText('On scene');
  await expect(rows.last()).toContainText('Cleared');

  await send(page, { type: 'NEW_LOG', payload: {
    ...base, id: 'fire', timestamp: ago(0), detectedTone: 'Station 1', transcription: 'Smoke in the building',
    insight: { transmissionId: 'fire', isIncident: true, callType: 'fire', address: '1 Main St', incidentStatus: 'dispatched' },
  } });
  await expect(rows).toHaveCount(3);
  await expect(rows.first()).toContainText('1 Main St');
  await expect(rows.first()).toHaveAttribute('data-urgent', 'true');
  await expect(rows.first().getByRole('img', { name: 'New' })).toBeVisible();

  await page.getByRole('tab', { name: 'Medical' }).click();
  await expect(rows).toHaveCount(1);
  await page.getByRole('tab', { name: 'All' }).click();
  await page.getByLabel('Hide cleared').click();
  await expect(rows).toHaveCount(2);

  await page.keyboard.press('ArrowDown');
  await page.keyboard.press('Enter');
  const detail = page.getByRole('region', { name: 'Incident details' });
  await expect(detail).toContainText('Smoke in the building');
  await expect(rows.first()).not.toHaveAttribute('data-urgent', 'true');
  await page.keyboard.press('Escape');
  await expect(detail).toHaveCount(0);

  await rows.last().click();
  await expect(detail).toContainText('Patient fell on the stairs.');
  await expect(detail).toContainText('Rescue 2 · on scene');
  const audio = page.waitForRequest('**/audio/m1.wav');
  await page.keyboard.press('ArrowDown');
  await page.keyboard.press(' ');
  await audio;
});

test.describe('on a phone', () => {
  test.use({ viewport: { width: 390, height: 780 } });

  test('an incident fills the screen, plays its calls, and closes back to the board', async ({ page }) => {
    await openBoard(page);
    const board = page.getByRole('grid', { name: 'Incidents' });
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(390);
    await board.getByText('Fall at 5 Elm St').click();
    await expect(board).toHaveCount(0);
    const audio = page.waitForRequest('**/audio/m2.wav');
    await page.getByRole('button', { name: /^Play the call at/ }).last().click();
    await audio;
    await page.getByRole('button', { name: 'Close incident' }).click();
    await expect(board).toBeVisible();
  });
});

test.describe('on the dashboard', () => {
  async function openDashboard(page: Page, panel: string, layout = 'ops') {
    await page.addInitScript(([p, l]) => {
      localStorage.setItem('dashboardMainPanel', p);
      localStorage.setItem('dashboardLayout', l);
    }, [panel, layout]);
    await page.route('**/api/ai/capabilities*', r => r.fulfill({ json: { enabled: true, supported: true } }));
    await page.route('**/api/ai/incidents*', r => r.fulfill({ json: calls }));
    await page.goto('/');
  }

  test('the main panel shows calls, both, or incidents, as chosen in Settings', async ({ page }) => {
    await page.route('**/api/settings', r => r.fulfill({ json: { TranscriptionBackend: 'remote', RemoteTranscriptionUrl: 'http://ai', AiFeaturesEnabled: 'true' } }));
    await page.route('**/api/transcription/remote/models*', r => r.fulfill({ json: [] }));
    await page.route('**/api/ai/capabilities*', r => r.fulfill({ json: { enabled: true, supported: true } }));
    await page.route('**/api/ai/incidents*', r => r.fulfill({ json: calls }));
    await page.goto('/');
    const board = page.getByRole('grid', { name: 'Incidents' });
    const log = page.getByTestId('transmission-log');
    const choose = async (name: string) => {
      await page.getByRole('button', { name: 'Settings' }).click();
      await page.getByRole('dialog').getByRole('button', { name: 'Display' }).click();
      await page.getByRole('tablist', { name: 'Main panel' }).getByRole('tab', { name }).click();
      await page.keyboard.press('Escape');
      await expect(page.getByRole('dialog')).toHaveCount(0);
    };
    await expect(log).toBeVisible();
    await expect(board).toHaveCount(0);
    await choose('Split');
    await expect(board).toBeVisible();
    await expect(log).toBeVisible();
    await choose('Incidents');
    await expect(board).toBeVisible();
    await expect(log).toHaveCount(0);
    await page.reload();
    await expect(board).toBeVisible();
    await expect(log).toHaveCount(0);
  });

  for (const layout of ['ops', 'classic']) {
    test(`split in ${layout}: keys work the board only while it has the focus, and calls play`, async ({ page }) => {
      await openDashboard(page, 'split', layout);
      const board = page.getByRole('grid', { name: 'Incidents' });
      const rows = board.getByRole('row').filter({ hasNot: page.getByRole('columnheader') });
      // The page itself, the board's code and then its data all have to load first.
      await expect(rows).toHaveCount(2, { timeout: 15_000 });
      await page.keyboard.press('ArrowDown');
      await expect(board.locator('[aria-selected=true]')).toHaveCount(0);

      await rows.first().click();
      const detail = page.getByRole('region', { name: 'Incident details' });
      await expect(detail).toContainText('Patient fell on the stairs.');
      const audio = page.waitForRequest('**/audio/m1.wav');
      await page.keyboard.press('ArrowDown');
      await page.keyboard.press(' ');
      await audio;
      await page.keyboard.press('Escape');
      await expect(detail).toHaveCount(0);
      await expect(page.getByTestId('transmission-log')).toBeVisible();
    });
  }

  test('a linked call brings up the call log until it is closed', async ({ page }) => {
    await openDashboard(page, 'incidents');
    const board = page.getByRole('grid', { name: 'Incidents' });
    await expect(board).toBeVisible();
    await page.goto('/?call=log1');
    const log = page.getByTestId('transmission-log');
    const back = page.getByRole('button', { name: 'Back to incidents' });
    await expect(back).toBeVisible();
    await expect(log).toBeVisible();
    await back.click();
    await expect(board).toBeVisible();
    await expect(log).toHaveCount(0);
  });

  test('without AI analysis the dashboard keeps to calls', async ({ page }) => {
    await openDashboard(page, 'incidents');
    await expect(page.getByRole('grid', { name: 'Incidents' })).toBeVisible();
    await page.route('**/api/ai/capabilities*', r => r.fulfill({ json: { enabled: false, supported: true } }));
    await page.reload();
    await expect(page.getByTestId('transmission-log')).toBeVisible();
    await expect(page.getByRole('grid', { name: 'Incidents' })).toHaveCount(0);
  });
});
