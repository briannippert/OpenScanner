import { test, expect } from '../fixtures';

test('P25 data and Call Map show the newest reported fix per radio', async ({ page }) => {
  const row = { id: 3, frequency: 155, alphaTag: 'Test Dispatch', nac: '827', kind: 'GPS', detail: 'Last fix',
    lat: 40.05, lon: -70.05, received: new Date().toISOString(), unitId: 12345, direction: 'SRC' };
  await page.route('**/api/p25-data*', route => route.fulfill({ json: [row, { ...row, id: 2, lat: 40.01 },
    { ...row, id: 1, kind: 'Preamble', detail: 'Packet Data Scan Preamble', lat: null, lon: null }] }));
  await page.route('**/api/ai/capabilities*', route => route.fulfill({ json: { enabled: true, supported: true } }));
  await page.route('**/api/ai/calls*', route => route.fulfill({ json: [] }));
  await page.route('https://tile.openstreetmap.org/**', route => route.abort());
  await page.goto('/p25-data');
  await expect(page.getByText(/Last fix · 40.05000/)).toBeVisible();
  await expect(page.getByText(/Packet Data Scan Preamble/)).toBeVisible();
  await page.getByRole('combobox', { name: 'Event type' }).click();
  await page.getByRole('option', { name: 'Reports' }).click();
  await expect(page.getByText(/Packet Data Scan Preamble/)).toHaveCount(0);
  await page.getByText('Preamble · 1').click();
  await expect(page.getByText(/Packet Data Scan Preamble/)).toBeVisible();
  await page.goto('/map');
  await page.getByText('Radio positions').click();
  const marker = page.locator('path.leaflet-interactive');
  await expect(marker).toHaveCount(1);
  await marker.click();
  await expect(page.locator('.leaflet-popup-content')).toContainText('Test Dispatch · 12345 · Last fix');
  await expect(page.locator('.leaflet-popup-content')).toContainText('40.05000');
});
