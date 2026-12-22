import { expect, type Page } from '@playwright/test';
import { channels, radios, test } from './demo';

/** Where the images go, relative to client/. */
const ASSETS = '../docs/assets';

const settle = (page: Page) => page.waitForTimeout(800);

/** Load the dashboard and dismiss the "enable live audio" prompt the way a user would. */
async function load(page: Page) {
  await page.goto('/');
  await expect(page.getByText('County PD Disp').first()).toBeVisible({ timeout: 30_000 });
  const prompt = page.getByText('Click anywhere to enable live audio');
  await prompt.click();
  await expect(prompt).toBeHidden();
}

async function openSettings(page: Page) {
  await page.getByRole('button', { name: 'Settings', exact: true }).click();
  await expect(page.getByRole('dialog')).toBeVisible();
  await settle(page);
}

const goTo = (page: Page, section: string) =>
  page.getByRole('navigation', { name: 'Settings sections' }).getByRole('button', { name: section }).click();

test.describe('desktop', () => {
  test.use({ viewport: { width: 1600, height: 900 } });

  test('dashboard', async ({ page }) => {
    await page.setViewportSize({ width: 1920, height: 1080 });
    await load(page);
    await page.getByRole('button', { name: 'Expand menu' }).click();
    await page.getByRole('button', { name: 'Expand Law enforcement' }).click();
    await page.getByRole('button', { name: 'Expand Fire and EMS' }).click();
    await page.mouse.move(0, 0);
    await settle(page);
    await page.screenshot({ path: `${ASSETS}/screenshot.png` });
  });

  test('channel dialogs', async ({ page }) => {
    await page.setViewportSize({ width: 1600, height: 1250 });
    await load(page);
    await page.getByRole('button', { name: 'Manage channels' }).click();
    const dialog = page.getByRole('dialog');
    await expect(dialog.getByRole('searchbox')).toBeVisible();
    await page.mouse.move(0, 0);
    await settle(page);
    await dialog.screenshot({ path: `${ASSETS}/manage-channels.png` });

    await dialog.getByRole('button', { name: 'Edit County PD Disp' }).click();
    await dialog.getByRole('button', { name: 'Advanced' }).click();
    await expect(dialog.getByLabel(/High priority/)).toBeChecked();
    await page.mouse.move(0, 0);
    await settle(page);
    await dialog.screenshot({ path: `${ASSETS}/channel-editor.png` });
  });

  test('dashboard classic', async ({ page }) => {
    await page.setViewportSize({ width: 1920, height: 1080 });
    await page.addInitScript(() => localStorage.setItem('dashboardLayout', 'classic'));
    await load(page);
    await page.getByRole('button', { name: 'Expand menu' }).click();
    await settle(page);
    await page.screenshot({ path: `${ASSETS}/dashboard-classic.png` });
  });

  test('transcript search', async ({ page }) => {
    await load(page);
    await page.getByRole('button', { name: 'Expand menu' }).click();
    await page.getByRole('button', { name: /Search commands/ }).click();
    await page.getByPlaceholder('Search transcripts, channels, or commands…').fill('Orchard');
    await expect(page.getByRole('button', { name: /County Fire Disp.*Orchard Lane/ }).first()).toBeVisible();
    await settle(page);
    await page.screenshot({ path: `${ASSETS}/transcript-search.png` });
  });

  test('display settings', async ({ page }) => {
    await load(page);
    await openSettings(page);
    await goTo(page, 'Display');
    await settle(page);
    await page.screenshot({ path: `${ASSETS}/settings-display.png` });
    await goTo(page, 'Call Information');
    await settle(page);
    await page.screenshot({ path: `${ASSETS}/settings-calls.png` });
  });

  test('settings', async ({ page }) => {
    test.setTimeout(120_000);
    await load(page);
    await openSettings(page);
    await page.screenshot({ path: `${ASSETS}/settings.png` });

    await goTo(page, 'Diagnostics');
    await expect(page.getByText(/Resources · last/)).toBeVisible();
    // Fast-forward two minutes so the CPU / memory graphs fill their window.
    for (let i = 0; i < 60; i++) {
      await page.clock.runFor(2000);
      await page.waitForTimeout(15);
    }
    await settle(page);
    await page.screenshot({ path: `${ASSETS}/settings-diagnostics.png` });

    await goTo(page, 'Software Update');
    await settle(page);
    await page.screenshot({ path: `${ASSETS}/settings-update.png` });
  });

  test('statistics', async ({ page }) => {
    await page.setViewportSize({ width: 1200, height: 1900 });
    await load(page);
    await page.getByRole('button', { name: 'Expand menu' }).click();
    await page.getByRole('button', { name: 'Statistics', exact: true }).click();
    await expect(page).toHaveURL(/\/stats$/);
    await expect(page.getByRole('heading', { name: 'Statistics' })).toBeVisible();
    await settle(page);
    await page.screenshot({ path: `${ASSETS}/statistics.png` });
  });

  test('call map', async ({ page }) => {
    await load(page);
    await page.getByRole('button', { name: 'Expand menu' }).click();
    await page.getByRole('button', { name: 'Call Map' }).click();
    await expect(page).toHaveURL(/\/map$/);
    await expect(page.getByText('42 Orchard Ln').first()).toBeVisible();
    await settle(page);
    await page.screenshot({ path: `${ASSETS}/call-map.png` });
  });

  test('daily report', async ({ page }) => {
    await load(page);
    await page.getByRole('button', { name: 'Expand menu' }).click();
    await page.getByRole('button', { name: /Daily Report/ }).click();
    await expect(page).toHaveURL(/\/report$/);
    await expect(page.getByText('42 Orchard Ln').first()).toBeVisible();
    await settle(page);
    await page.screenshot({ path: `${ASSETS}/daily-report.png` });
  });

  test('channel sounds bad', async ({ page }) => {
    await page.setViewportSize({ width: 1600, height: 1250 });
    await page.route(/\/api\/channels(\?.*)?$/, (route) => route.fulfill({ json: [{
      ...channels[1], tone: '136.5', highPriority: false,
    }, channels[0]] }));
    await page.route(/\/api\/transmissions\?channel=/, (route) => route.fulfill({ json: {
      items: [{ id: 'last', timestamp: new Date().toISOString(), frequency: channels[1].frequency, alphaTag: channels[1].alphaTag, description: '', audio_path: 'last.wav' }],
      nextCursor: null,
    } }));
    await load(page);
    await page.getByRole('button', { name: 'Manage channels' }).click();
    const dialog = page.getByRole('dialog');
    await dialog.getByRole('button', { name: 'Edit County Fire Disp' }).click();
    await dialog.getByRole('button', { name: 'Check the sound' }).click();
    await expect(dialog.getByText('Last call:')).toBeVisible();
    await page.mouse.move(0, 0);
    await settle(page);
    await dialog.screenshot({ path: `${ASSETS}/channel-sounds-bad.png` });
  });

  test('unplugged radio', async ({ page }) => {
    await page.route(/\/api\/radios(\?.*)?$/, (route) => route.fulfill({ json: {
      ...radios,
      devices: [radios.devices[0], { ...radios.devices[1], label: 'Spare', attached: false, index: null, role: 'Unplugged' }],
      plan: {
        ...radios.plan, scanned: 6, unscannedChannelIds: [5, 7], devices: radios.plan.devices.slice(0, 1),
      },
    } }));
    await load(page);
    await openSettings(page);
    await goTo(page, 'Radios');
    await expect(page.getByRole('button', { name: 'Remove Spare' })).toBeVisible();
    await settle(page);
    await page.screenshot({ path: `${ASSETS}/settings-radios.png` });
  });
});

test.describe('phone', () => {
  test.use({ viewport: { width: 390, height: 844 }, deviceScaleFactor: 2, isMobile: true, hasTouch: true });

  test('settings tabs', async ({ page }) => {
    await load(page);
    await page.getByRole('button', { name: 'More actions', exact: true }).click();
    await page.getByRole('menuitem', { name: 'Settings' }).click();
    await expect(page.getByRole('dialog')).toBeVisible();
    await settle(page);
    await page.screenshot({ path: `${ASSETS}/settings-phone.png` });
  });
});
