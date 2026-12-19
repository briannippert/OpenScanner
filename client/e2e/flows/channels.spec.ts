import { test, expect, mockChannels } from '../fixtures';

test.describe('Channel Management', () => {
  test.beforeEach(async ({ page }) => {
    await page.goto('/');
    // Open Channel Manager
    await page.locator('button:has(svg[data-testid="EditIcon"])').click({ force: true });
    // Wait for the dialog itself: the button's "Manage channels" tooltip also matches
    // this text, and the dialog's code is loaded on demand.
    await expect(page.getByRole('dialog').getByText('Manage Channels')).toBeVisible();
  });

  test('lists existing channels', async ({ page }) => {
    for (const channel of mockChannels) {
        await expect(page.getByRole('dialog').getByText(channel.alphaTag)).toBeVisible();
    }
  });

  test('sets up a trunked P25 system', async ({ page }) => {
    let saved: Record<string, unknown> | undefined;
    await page.route(/\/api\/channels/, async route => {
      if (route.request().method() === 'POST') {
        saved = route.request().postDataJSON();
        await route.fulfill({ status: 201, json: { id: 99 } });
      } else {
        await route.fulfill({ json: mockChannels });
      }
    });

    await page.getByRole('button', { name: 'Add Channel' }).click();
    await page.getByLabel('Frequency (MHz)').fill('851.5');
    await page.getByLabel('Name').fill('County');
    await page.getByLabel('Trunked system').check();
    await page.getByLabel('Talkgroups').fill('police');
    await page.getByRole('button', { name: 'Save' }).click();
    expect(saved).toBeUndefined();

    await page.getByLabel('Talkgroups').fill('1201, 1305');
    await page.getByRole('button', { name: 'Save' }).click();
    await expect.poll(() => saved).toMatchObject({ mode: 'P25', p25Trunking: true, p25Talkgroups: '1201, 1305' });
  });

  test('asks for all the P25 Phase 2 system IDs, in hex', async ({ page }) => {
    let saved: Record<string, unknown> | undefined;
    await page.route(/\/api\/channels/, async route => {
      if (route.request().method() === 'POST') {
        saved = route.request().postDataJSON();
        await route.fulfill({ status: 201, json: { id: 99 } });
      } else {
        await route.fulfill({ json: mockChannels });
      }
    });

    await page.getByRole('button', { name: 'Add Channel' }).click();
    await page.getByLabel('Frequency (MHz)').fill('771.10625');
    await page.getByLabel('Name').fill('Phase 2');
    await page.getByLabel('P25 phase').click();
    await page.getByRole('option', { name: 'Phase 2 (TDMA)' }).click();
    await page.getByLabel('WACN').fill('BEE0G');
    await page.getByLabel('System ID').fill('2D1');
    await page.getByRole('button', { name: 'Save' }).click();
    await page.getByLabel('NAC').fill('2D4');
    await page.getByRole('button', { name: 'Save' }).click();
    expect(saved).toBeUndefined();

    await page.getByLabel('WACN').fill('BEE00');
    await page.getByRole('button', { name: 'Save' }).click();
    await expect.poll(() => saved).toMatchObject({
      mode: 'P25', p25Phase: 2, p25Wacn: 'BEE00', p25SystemId: '2D1', tone: '2D4', p25Demodulation: 'auto',
    });
  });

  test('can add an encryption key, and is stopped by one of the wrong length', async ({ page }) => {
    let saved: { encryptionKeys?: unknown } | undefined;
    await page.route(/\/api\/channels/, async route => {
      if (route.request().method() === 'POST') {
        saved = route.request().postDataJSON();
        await route.fulfill({ status: 201, json: { id: 99 } });
      } else {
        await route.fulfill({ json: mockChannels });
      }
    });

    await page.getByRole('button', { name: 'Add Channel' }).click();
    await page.getByLabel('Frequency (MHz)').fill('158.000');
    await page.getByLabel('Name').fill('Encrypted');
    await page.getByRole('button', { name: 'Advanced' }).click();
    const keys = page.getByRole('group', { name: 'Encryption keys' });
    await keys.getByRole('button', { name: 'Add key' }).click();
    await keys.getByLabel('Key ID (hex)').fill('12');
    const key = keys.locator('input[type="password"]');

    // Closed again, so that Save has to bring the bad field back into view.
    await key.fill('abcd');
    await page.getByRole('button', { name: 'Advanced' }).click();
    await expect(key).toBeHidden();
    await page.getByRole('button', { name: 'Save' }).click();
    await expect(key).toBeVisible();
    expect(saved).toBeUndefined();

    await key.fill('ab'.repeat(32));
    await page.getByRole('button', { name: 'Save' }).click();
    await expect.poll(() => saved?.encryptionKeys).toEqual([{ type: 'aes256', keyId: 0x12, hasKey: false, key: 'ab'.repeat(32) }]);
  });

  test('can add new channel', async ({ page }) => {
    const newChannelName = 'New Test Channel';
    
    await page.route(/\/api\/channels/, async route => {
       if (route.request().method() === 'POST') {
           const postData = route.request().postDataJSON();
           expect(postData.alphaTag).toBe(newChannelName);
           await route.fulfill({ status: 201, json: { ...postData, id: 99 } });
       } else {
           await route.fulfill({ json: mockChannels });
       }
    });

    // Click Add Channel (Fab with AddIcon)
    await page.locator('button:has(svg[data-testid="AddIcon"])').click();
    
    // Fill Form
    await page.getByLabel('Frequency (MHz)').fill('158.000');
    await page.getByLabel('Name').fill(newChannelName);
    
    // Save
    await page.getByRole('button', { name: 'Save' }).click();
    
    // Verify dialog is still visible (or toast appeared) - adjusting expectation based on typical flow
    // Assuming successful save closes the form but keeps manager open, or refreshes list
    // The previous test checked for 'Manage Channels' visibility which implies we stay in manager
    await expect(page.getByText('Manage Channels')).toBeVisible();
  });

  test('can require a typed tone', async ({ page }) => {
    let saved: { tone?: string; ctcssHz?: number } | undefined;
    await page.route(/\/api\/channels/, async route => {
      if (route.request().method() === 'POST') {
        saved = route.request().postDataJSON();
        await route.fulfill({ status: 201, json: { id: 99 } });
      } else {
        await route.fulfill({ json: mockChannels });
      }
    });
    await page.getByRole('button', { name: 'Add Channel' }).click();
    await page.getByLabel('Frequency (MHz)').fill('158.000');
    await page.getByLabel('Name').fill('Toned');
    await page.getByRole('combobox').first().click();
    await page.getByRole('option', { name: 'NFM (Analog)' }).click();
    await page.getByLabel('Tone', { exact: true }).fill('136.5');
    await expect(page.getByText(/only a note for now/)).toBeVisible();
    await page.getByLabel('Only open for this tone').click();
    await page.getByRole('button', { name: 'Save' }).click();
    await expect.poll(() => saved).toMatchObject({ tone: '136.5', ctcssHz: 136.5 });
  });

  test('can edit existing channel', async ({ page }) => {
    const channelToEdit = mockChannels[0];
    const updatedName = 'Updated Channel Name';

    await page.route(/\/api\/channels\/1/, async route => {
        if (route.request().method() === 'PUT') {
            const data = route.request().postDataJSON();
            expect(data.alphaTag).toBe(updatedName);
            await route.fulfill({ status: 200, json: { ...data } });
        }
    });

    // Find the list item for the channel and click edit
    const listItem = page.getByRole('listitem').filter({ hasText: channelToEdit.alphaTag });
    await listItem.locator('button:has(svg[data-testid="EditIcon"])').click();
    
    // If clicking opens edit form:
    await page.getByLabel('Name').fill(updatedName);
    await page.getByRole('button', { name: 'Save' }).click();
    
    await expect(page.getByText('Manage Channels')).toBeVisible();
  });

  test('can delete channel', async ({ page }) => {
    const channelToDelete = mockChannels[1];
    let deleteRequested = false;

    await page.route(/\/api\/channels\/2/, async route => {
        if (route.request().method() === 'DELETE') {
            deleteRequested = true;
            await route.fulfill({ status: 200 });
        }
    });

    const listItem = page.getByRole('dialog').getByRole('listitem').filter({ hasText: channelToDelete.alphaTag });
    
    // Delete asks first; nothing is sent until it is confirmed.
    await listItem.locator('button:has(svg[data-testid="DeleteIcon"])').click();
    const confirm = page.getByRole('dialog', { name: /Delete channel/ });
    await expect(confirm).toBeVisible();
    expect(deleteRequested).toBe(false);
    await confirm.getByRole('button', { name: 'Delete' }).click();

    await expect.poll(() => deleteRequested).toBeTruthy();
  });
});
