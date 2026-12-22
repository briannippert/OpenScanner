import { expect, type Page } from '@playwright/test';
import { test } from '../../screenshots/demo';

/** A short silent recording: 8 kHz, 16-bit mono. */
function wav(seconds: number): Buffer {
  const data = Math.round(8000 * seconds) * 2;
  const b = Buffer.alloc(44 + data);
  b.write('RIFF', 0); b.writeUInt32LE(36 + data, 4); b.write('WAVEfmt ', 8); b.writeUInt32LE(16, 16);
  b.writeUInt16LE(1, 20); b.writeUInt16LE(1, 22); b.writeUInt32LE(8000, 24); b.writeUInt32LE(16000, 28);
  b.writeUInt16LE(2, 32); b.writeUInt16LE(16, 34); b.write('data', 36); b.writeUInt32LE(data, 40);
  return b;
}

/** Loads the dashboard with recordings of this length; returns the recordings asked for, in order. */
async function load(page: Page, seconds: number) {
  const requested: string[] = [];
  await page.route(/\/audio\/[\w-]+\.wav$/, route => {
    requested.push(route.request().url().split('/').pop()!);
    return route.fulfill({ contentType: 'audio/wav', body: wav(seconds) });
  });
  await page.goto('/');
  await page.getByText('Click anywhere to enable live audio').click();
  await expect(page.getByText('Click anywhere to enable live audio')).toBeHidden();
  return requested;
}

const rows = (page: Page) => page.getByTestId('transmission-log').getByRole('listitem');

test('play all goes on through the newer calls and then closes the player', async ({ page }) => {
  const requested = await load(page, 1.5);
  const third = rows(page).nth(2);
  await third.hover();
  await third.getByRole('button', { name: 'Play all from here' }).click();
  await expect(page.getByText('2 left')).toBeVisible();
  await expect.poll(() => requested.length, { timeout: 10_000 }).toBe(3);
  expect(new Set(requested).size).toBe(3);
  await expect(page.getByRole('slider', { name: 'Seek' })).toBeHidden({ timeout: 10_000 });
  expect(requested).toHaveLength(3);
});

test('row buttons fit beside the transcript', async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 800 });
  await load(page, 1);
  const row = rows(page).filter({ hasText: 'Medic 31 en route' });
  await row.hover();
  const transcript = (await row.getByText('Medic 31 en route').boundingBox())!;
  const edge = (await row.boundingBox())!;
  for (const name of ['Add to favorites', 'Play recording', 'Play all from here', 'Delete recording']) {
    const box = (await row.getByRole('button', { name }).boundingBox())!;
    expect(box.x, name).toBeGreaterThanOrEqual(transcript.x + transcript.width);
    expect(box.x + box.width, name).toBeLessThanOrEqual(edge.x + edge.width);
  }
});

test('keys play, move between calls, pause and mute', async ({ page }) => {
  const requested = await load(page, 20);
  await page.keyboard.press('n');
  await expect(page.getByRole('button', { name: 'Pause', exact: true })).toBeVisible();
  await page.keyboard.press('p');
  await expect.poll(() => requested.length).toBe(2);
  expect(requested[1]).not.toBe(requested[0]);
  await expect(page.getByRole('button', { name: 'Pause', exact: true })).toBeVisible();
  await page.keyboard.press('k');
  await expect(page.getByRole('button', { name: 'Play', exact: true })).toBeVisible();
  await page.keyboard.press('m');
  await expect(page.locator('header').getByRole('button', { name: 'Unmute' })).toBeVisible();
  await page.keyboard.press('m');
  await expect(page.locator('header').getByRole('button', { name: 'Mute' })).toBeVisible();
});

test('hold acts on the channel on air, and typing in search does nothing', async ({ page }) => {
  const holds: string[] = [];
  await page.route(/\/api\/scanner\/hold$/, route => {
    holds.push(route.request().postData() ?? '');
    return route.fulfill({ json: {} });
  });
  await load(page, 1);
  await page.getByRole('textbox', { name: 'Search logs' }).pressSequentially('hs');
  expect(holds).toEqual([]);
  await page.getByRole('textbox', { name: 'Search logs' }).blur();
  await page.keyboard.press('h');
  await expect.poll(() => holds).toEqual([JSON.stringify({ frequency: 155.0325 })]);
});

test('? lists the shortcuts, and search opens a setting', async ({ page }) => {
  await load(page, 1);
  await page.keyboard.press('?');
  await expect(page.getByRole('dialog')).toContainText('Skip the current transmission');
  await page.keyboard.press('Escape');
  await expect(page.getByRole('dialog')).toBeHidden();
  await page.keyboard.press('Control+k');
  await page.getByRole('dialog').getByRole('textbox').fill('powerdms');
  await page.getByText('PowerDMS department').click();
  await expect(page.getByRole('heading', { name: 'Call Information' })).toBeVisible();
  await expect(page.locator('[data-focused]')).toBeInViewport({ ratio: 1 });
});

test('the seek bar stays usable on a phone', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await load(page, 20);
  await rows(page).first().getByRole('button', { name: 'Play recording' }).click();
  const bar = page.getByRole('slider', { name: 'Seek' });
  await expect(bar).toBeInViewport({ ratio: 1 });
  expect((await bar.boundingBox())!.width).toBeGreaterThan(300);
  await expect(page.getByRole('button', { name: 'Next call' })).toBeInViewport({ ratio: 1 });
});

test.describe('classic layout on a phone', () => {
  test.use({ viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true });
  test('row buttons leave the text uncovered', async ({ page }) => {
    await page.addInitScript(() => localStorage.setItem('dashboardLayout', 'classic'));
    await load(page, 1);
    const row = rows(page).filter({ hasText: 'Medic 31 en route' });
    const play = row.getByRole('button', { name: 'Play recording' });
    await play.scrollIntoViewIfNeeded();
    const text = (await row.getByText('Medic 31 en route').boundingBox())!;
    expect((await play.boundingBox())!.x).toBeGreaterThanOrEqual(text.x + text.width);
    await row.getByRole('button', { name: 'More actions for this recording' }).click();
    await expect(page.getByRole('menuitem', { name: 'Play all from here' })).toBeVisible();
  });
  test('channel buttons stay on their card', async ({ page }) => {
    await page.addInitScript(() => localStorage.setItem('dashboardLayout', 'classic'));
    await load(page, 1);
    const all = page.locator('button').filter({ hasText: /^(mon|hold|avoid)$/i });
    await expect(all.first()).toBeVisible();
    const cut = await all.evaluateAll(buttons => buttons.filter(b => {
      const row = b.parentElement!.getBoundingClientRect();
      return b.getBoundingClientRect().right > row.right + 1;
    }).length);
    expect(await all.count()).toBeGreaterThan(10);
    expect(cut).toBe(0);
  });
});
