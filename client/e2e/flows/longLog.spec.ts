import { expect } from '@playwright/test';
import { test } from '../../screenshots/demo';

// Transcripts of different lengths, so rows differ in height and a guessed height is wrong.
const calls = Array.from({ length: 200 }, (_, i) => ({
  id: `call-${i}`, timestamp: new Date(Date.UTC(2026, 11, 20) - i * 60_000).toISOString(), frequency: 155, alphaTag: `Call ${i}`,
  description: '', audio_path: 'x.mp3', duration: 4, transcription: 'Engine four respond to the report of smoke. '.repeat(1 + i % 4),
}));

test('a link to a call far down a long list shows that call', async ({ page }) => {
  await page.route(/\/api\/history$/, r => r.fulfill({ json: calls, headers: { 'X-Call-List-Length': '200' } }));
  await page.goto('/?call=call-150');
  const row = page.locator('[data-log-row]').filter({ hasText: 'Call 150' });
  // How far the row's middle is from the list's, once scrolling has finished.
  await expect.poll(() => row.evaluate(el => {
    const list = el.closest('[data-log-scroll]')!.getBoundingClientRect();
    const box = el.getBoundingClientRect();
    return Math.abs((box.top + box.bottom) / 2 - (list.top + list.bottom) / 2);
  }), { timeout: 20_000 }).toBeLessThan(40);
});
