import { expect, type Page } from '@playwright/test';
import { test } from '../../screenshots/demo';

/** Load the dashboard and dismiss the "enable live audio" prompt, which lies over the header. */
async function load(page: Page) {
  await page.goto('/');
  const prompt = page.getByText('Click anywhere to enable live audio');
  await prompt.click();
  await expect(prompt).toBeHidden();
}

/** Make the demo's scanner state one that holds a channel, which adds HOLD and RESUME to the header. */
async function holdChannel(page: Page) {
  await page.addInitScript(() => {
    const parse = JSON.parse;
    JSON.parse = (text, reviver) => {
      const value = parse(text, reviver);
      if (value?.type === 'STATE_UPDATE') value.payload.manualHoldFrequency = 155.0325;
      return value;
    };
  });
}

/** The busy demo state (update available, two live channels) at the sizes that used to break. */
for (const held of [false, true]) for (const width of [320, 390, 600, 820, 900, 1200, 1280]) {
  test(`header controls stay on screen at ${width}px${held ? ' while holding' : ''}`, async ({ page }) => {
    if (held) await holdChannel(page);
    await page.setViewportSize({ width, height: 844 });
    await load(page);
    await expect(page.getByText('County PD Disp').first()).toBeVisible();
    const header = page.locator('header');
    const last = width < 600 ? header.getByRole('button', { name: 'More actions' }) : header.locator('.MuiSlider-root:visible');
    await expect(last).toBeInViewport({ ratio: 1 });
    await expect(header.getByRole('button', { name: 'Mute' })).toBeInViewport({ ratio: 1 });

    if (held) await expect(header.getByText('RESUME')).toBeInViewport({ ratio: 1 });
    if (width < 600) {
      await last.click();
      await expect(page.getByRole('menuitem', { name: 'Settings' })).toBeInViewport({ ratio: 1 });
      await expect(page.getByRole('menu').locator('.MuiSlider-root')).toBeInViewport({ ratio: 1 });
      await page.getByRole('menuitem', { name: 'Update available' }).click();
      await expect(page.getByRole('dialog')).toBeVisible();
    }
  });
}

test('a call row plays from its icon and keeps its transcript uncovered', async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 800 });
  await page.route(/\/audio\/d04\.wav/, route => route.fulfill({ status: 404, body: '' }));
  await load(page);
  const row = page.getByTestId('transmission-log').getByRole('listitem').filter({ hasText: 'Medic 31 en route' });
  await row.hover();
  const favorite = row.getByRole('button', { name: 'Add to favorites' });
  await expect(favorite).toBeInViewport({ ratio: 1 });
  const transcript = (await row.getByText('Medic 31 en route').boundingBox())!;
  expect((await favorite.boundingBox())!.x).toBeGreaterThanOrEqual(transcript.x + transcript.width);

  const requested = page.waitForRequest(/\/audio\/d04\.wav/);
  await row.getByRole('button', { name: 'Play recording' }).click();
  await requested;
});

test('a collapsed group shows which of its channels are live', async ({ page }) => {
  await load(page);
  await expect(page.getByRole('button', { name: 'Expand Law enforcement' })).toContainText('1 live: County PD Disp');
  await expect(page.getByRole('button', { name: 'Expand Fire and EMS' })).toContainText('1 live: Fireground 1');
});

test('a narrow window with a mouse keeps transcripts readable', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await load(page);
  const transcript = page.getByTestId('transmission-log').getByText('Engine 31 on scene');
  expect((await transcript.boundingBox())!.width).toBeGreaterThan(180);
});

test('a laptop shows channel names in full, also in a wide font', async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 800 });
  await load(page);
  await page.getByRole('button', { name: 'Expand Law enforcement' }).click();
  await page.getByRole('button', { name: 'Expand Fire and EMS' }).click();
  await expect(page.getByRole('button', { name: 'Clear events' })).toBeInViewport({ ratio: 1 });
  const names = page.locator('[data-channel-name]');
  await expect(names).toHaveCount(9); // eight channels and the live strip
  const clipped = () => names.evaluateAll(all => all
    .filter(n => n.scrollWidth > n.clientWidth || n.scrollHeight > n.clientHeight + 1).map(n => n.textContent));
  expect(await clipped()).toEqual([]);
  // Fonts differ between devices; the widest common ones take about this much more room.
  await page.addStyleTag({ content: '[data-channel-name] { letter-spacing: 1.5px !important; }' });
  expect(await clipped()).toEqual([]);
});

test('no text on the dashboard is smaller than 11px', async ({ page }) => {
  await load(page);
  const small = await page.locator('#root *').evaluateAll(all => all
    .filter(e => [...e.childNodes].some(n => n.nodeType === 3 && n.textContent!.trim()) && parseFloat(getComputedStyle(e).fontSize) < 11)
    .map(e => `${e.textContent} ${getComputedStyle(e).fontSize}`));
  expect(small).toEqual([]);
});

for (const width of [320, 390, 1180]) {
  test.describe(`touch screen ${width}px wide`, () => {
    test.use({ viewport: { width, height: 844 }, isMobile: true, hasTouch: true });

    test('controls are finger-sized and nothing runs off the side', async ({ page }) => {
      await load(page);
      const header = page.locator('header');
      await expect(width < 600 ? header.getByRole('button', { name: 'More actions' }) : header.locator('.MuiSlider-root:visible')).toBeInViewport({ ratio: 1 });
      const small = await page.locator('.MuiIconButton-root:visible, .MuiButton-root:visible, [role=tab]:visible').evaluateAll(all => all
        .map(e => ({ name: e.getAttribute('aria-label') ?? e.textContent, ...e.getBoundingClientRect().toJSON() }))
        .filter(b => b.height < 44 || b.width < 44).map(b => `${b.name} ${b.width}x${b.height}`));
      expect(small).toEqual([]);
    });

    test('a call row keeps the other actions in a menu', async ({ page }) => {
      await load(page);
      const row = page.getByTestId('transmission-log').getByRole('listitem').filter({ hasText: 'Medic 31 en route' });
      await expect(row.getByRole('button')).toHaveCount(2);
      await row.getByRole('button', { name: /More actions/ }).tap();
      await expect(page.getByRole('menuitem', { name: 'Download recording' })).toHaveAttribute('href', '/audio/d04.wav');
      await page.getByRole('menuitem', { name: 'Delete recording' }).tap();
      await expect(page.getByRole('dialog')).toContainText('Delete recording?');
    });
  });
}

test('expanded groups keep their height and the channel list scrolls', async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 420 }); // short, so a few channels already overflow
  await load(page);
  await page.getByRole('button', { name: 'Expand Law enforcement' }).click();
  await page.getByRole('button', { name: 'Expand Fire and EMS' }).click();
  const list = page.locator('[data-channel-scroll]');
  const sizes = await list.evaluate(l => ({
    scrolls: l.scrollHeight > l.clientHeight,
    squashed: [...l.children].filter(c => c.scrollHeight > c.clientHeight + 1).length,
  }));
  expect(sizes).toEqual({ scrolls: true, squashed: 0 });
  await page.getByRole('button', { name: 'Hold Schools Bus' }).scrollIntoViewIfNeeded();
  await expect(page.getByRole('button', { name: 'Hold Schools Bus' })).toBeInViewport({ ratio: 1 });
});

test('an open sidebar leaves transcripts readable', async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 800 });
  await load(page);
  await page.getByRole('button', { name: 'Expand menu' }).click();
  const log = page.getByTestId('transmission-log');
  await expect(log.getByRole('button', { name: 'More actions for this recording' }).first()).toBeVisible();
  expect((await log.getByText('Engine 31 on scene').boundingBox())!.width).toBeGreaterThan(250);
  await expect(log.getByText('Browse', { exact: true })).toBeInViewport({ ratio: 1 });

  await page.getByRole('button', { name: 'Collapse menu' }).click();
  await expect(log.getByText('TRANSCRIPT', { exact: true })).toBeVisible(); // back to one line per call
});
