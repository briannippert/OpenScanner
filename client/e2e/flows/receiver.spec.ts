import { test, expect } from '../fixtures';

test.describe('DM-1701 receiver', () => {
  test.beforeEach(async ({ page }) => {
    let zone = 0;
    await page.route(/\/api\/receiver/, async route => {
      if (route.request().method() === 'PUT') zone = route.request().postDataJSON().zone;
      await route.fulfill({ json: { name: 'DM-1701', isSdr: false, zones: ['HOME', 'WORK'], zone } });
    });
    await page.goto('/');
  });

  test('picks a zone and hides the SDR controls', async ({ page }) => {
    await expect(page.getByText('DM-1701 READY')).toBeVisible();
    await expect(page.getByRole('button', { name: /^Monitor / })).toHaveCount(0);
    await page.getByRole('combobox', { name: 'DM-1701 zone' }).click();
    const put = page.waitForRequest(r => r.url().includes('/api/receiver/zone') && r.method() === 'PUT');
    await page.getByRole('option', { name: 'WORK' }).click();
    expect((await put).postDataJSON()).toEqual({ zone: 1 });
    await expect(page.getByRole('combobox', { name: 'DM-1701 zone' })).toHaveText('WORK');
  });

  test('edits the channels on the radio', async ({ page }) => {
    await page.getByRole('button', { name: 'Manage channels' }).click();
    await expect(page.getByRole('button', { name: /^Delete / }).first()).toBeVisible();
    await page.getByRole('button', { name: 'Edit Police Dispatch' }).click();
    await expect(page.getByText(/Saved on the DM-1701, in every zone/)).toBeVisible();
    await expect(page.getByLabel('Talkgroup ID')).toHaveCount(0);
    const put = page.waitForRequest(r => /\/api\/channels\/\d+$/.test(r.url()) && r.method() === 'PUT');
    await page.getByLabel('Name').fill('SPD');
    await page.getByRole('button', { name: 'Save' }).click();
    expect((await put).postDataJSON().alphaTag).toBe('SPD');
  });
});
