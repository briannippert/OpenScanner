import { test, expect } from '../fixtures';

test.describe('Scanner Control', () => {
  test.beforeEach(async ({ page }) => {
    await page.goto('/');
  });

  test('clicking channel card triggers hold', async ({ page }) => {
    let holdRequestSent = false;
    await page.route(/\/api\/scanner\/hold/, async route => {
        const data = route.request().postDataJSON();
        if (route.request().method() === 'PUT' && data.frequency === 155.000) {
            holdRequestSent = true;
        }
        await route.fulfill({ status: 200 });
    });

    // Hold "Police Dispatch" from the channel list (same label in the Ops and Classic layouts)
    await page.getByRole('button', { name: 'Hold Police Dispatch' }).click({ force: true });
    
    // Verify API call
    await expect.poll(() => holdRequestSent).toBeTruthy();
  });

  test('holds from the classic layout too', async ({ page }) => {
    let holdRequestSent = false;
    await page.route(/\/api\/scanner\/hold/, async route => {
        if (route.request().method() === 'PUT') holdRequestSent = true;
        await route.fulfill({ status: 200 });
    });
    await page.evaluate(() => localStorage.setItem('dashboardLayout', 'classic'));
    await page.reload();

    await expect(page.getByText('Channel Control')).toBeVisible();
    await page.locator('.MuiCard-root').filter({ hasText: 'Police Dispatch' }).getByRole('button', { name: 'Hold Police Dispatch' }).click({ force: true });
    await expect.poll(() => holdRequestSent).toBeTruthy();
  });

  test('shows measured signal power instead of the legacy percentage', async ({ page }) => {
    await expect(page.getByRole('button', { name: 'Hold Police Dispatch' })).toBeVisible();
    await page.evaluate(() => {
      const { mockWebSockets } = window as Window & { mockWebSockets: WebSocket[] };
      const ws = mockWebSockets.find(w => w.url.includes('/ws/control'))!;
      ws.onmessage?.(new MessageEvent('message', {
        data: JSON.stringify({
          type: 'STATE_UPDATE',
          payload: { status: 'RECEIVING', signalStrength: 77, currentSignalDb: -27.4,
            isHardwareConnected: true, currentFrequency: 155.000 },
        }),
      }));
    });
    await expect(page.getByText('-27.4 dBFS', { exact: true })).toBeVisible();
  });
});
