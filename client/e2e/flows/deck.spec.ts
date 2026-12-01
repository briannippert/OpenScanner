import { test, expect, mockChannels } from '../fixtures';

// The Steam Deck page at the Deck's native resolution, with a fake controller.
test.use({ viewport: { width: 1280, height: 800 } });

test.describe('Steam Deck page', () => {
  test.beforeEach(async ({ page }) => {
    await page.addInitScript(() => {
      const button = () => ({ pressed: false, touched: false, value: 0 });
      const pad = {
        id: 'Steam Virtual Gamepad', index: 0, connected: true, mapping: 'standard', timestamp: 0,
        buttons: Array.from({ length: 17 }, button), axes: [0, 0, 0, 0],
      };
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      const w = window as any;
      w.__pad = pad;
      w.__press = (i: number, down: boolean) => { pad.buttons[i] = { pressed: down, touched: down, value: down ? 1 : 0 }; };
      Object.defineProperty(navigator, 'getGamepads', { value: () => [pad, null, null, null] });
    });
    await page.goto('/deck');
  });

  // Press and release a standard-mapping button, giving the rAF poll a few frames each way.
  const press = async (page: import('@playwright/test').Page, index: number) => {
    await page.evaluate(i => (window as unknown as { __press: (i: number, d: boolean) => void }).__press(i, true), index);
    await page.waitForTimeout(80);
    await page.evaluate(i => (window as unknown as { __press: (i: number, d: boolean) => void }).__press(i, false), index);
    await page.waitForTimeout(80);
  };

  test('starts with the start screen and dismisses it with A', async ({ page }) => {
    const start = page.getByRole('button', { name: 'Start OpenScanner' });
    await expect(start).toBeVisible();
    await press(page, 0);
    await expect(start).toBeHidden();
    await expect(page.getByRole('tab', { name: 'Scanner' })).toHaveAttribute('aria-selected', 'true');
  });

  test('bumpers switch tabs and channels show as tiles', async ({ page }) => {
    await page.getByRole('button', { name: 'Start OpenScanner' }).click();
    await press(page, 5); // RB
    await expect(page.getByRole('tab', { name: 'Channels' })).toHaveAttribute('aria-selected', 'true');
    for (const ch of mockChannels) {
      await expect(page.getByRole('button', { name: `Hold ${ch.alphaTag}` })).toBeVisible();
    }
    await press(page, 4); // LB
    await expect(page.getByRole('tab', { name: 'Scanner' })).toHaveAttribute('aria-selected', 'true');
  });

  test('Menu opens the drawer and B closes it', async ({ page }) => {
    await page.getByRole('button', { name: 'Start OpenScanner' }).click();
    await press(page, 9); // Menu
    const settings = page.getByRole('button', { name: 'Settings' });
    await expect(settings).toBeVisible();
    await press(page, 1); // B
    await expect(settings).toBeHidden();
  });

  test('D-pad moves focus between controls', async ({ page }) => {
    await page.getByRole('button', { name: 'Start OpenScanner' }).click();
    await press(page, 5); // to Channels
    await press(page, 13); // down: focus lands on the first navigable control
    const first = await page.evaluate(() => document.activeElement?.getAttribute('aria-label') ?? document.activeElement?.textContent);
    await press(page, 15); // right
    const second = await page.evaluate(() => document.activeElement?.getAttribute('aria-label') ?? document.activeElement?.textContent);
    expect(first).toBeTruthy();
    expect(second).toBeTruthy();
    expect(second).not.toEqual(first);
  });
});
