import { expect, type Page } from '@playwright/test';
import { test } from './demo';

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
    await settle(page);
    await page.screenshot({ path: '../screenshot.png' });
    await page.screenshot({ path: `${ASSETS}/screenshot.png` });
  });

  test('dashboard classic', async ({ page }) => {
    await page.setViewportSize({ width: 1920, height: 1080 });
    await page.addInitScript(() => localStorage.setItem('dashboardLayout', 'classic'));
    await load(page);
    await settle(page);
    await page.screenshot({ path: `${ASSETS}/dashboard-classic.png` });
  });

  test('display settings', async ({ page }) => {
    await load(page);
    await openSettings(page);
    await goTo(page, 'Display');
    await settle(page);
    await page.screenshot({ path: `${ASSETS}/settings-display.png` });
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
    await page.getByRole('button', { name: 'Statistics', exact: true }).click();
    await expect(page.getByRole('dialog')).toBeVisible();
    await settle(page);
    await page.getByRole('dialog').screenshot({ path: `${ASSETS}/statistics.png` });
  });
});

test.describe('phone', () => {
  test.use({ viewport: { width: 390, height: 844 }, deviceScaleFactor: 2, isMobile: true, hasTouch: true });

  test('settings tabs', async ({ page }) => {
    await load(page);
    await page.getByRole('button', { name: 'More actions' }).click();
    await page.getByRole('menuitem', { name: 'Settings' }).click();
    await expect(page.getByRole('dialog')).toBeVisible();
    await settle(page);
    await page.screenshot({ path: `${ASSETS}/settings-phone.png` });
  });
});
