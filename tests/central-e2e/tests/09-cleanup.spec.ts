// SPDX-License-Identifier: GPL-3.0-only
// Runs after all other specs (also failed ones) and removes what this run made: only names that start with its prefix.
import { expect, Locator, Page, test } from '@playwright/test';
import { deleteAccount } from '../support/accounts';
import { emailPrefix, prefix, runId } from '../support/env';
import { searchBox } from '../support/library';
import { deleteOpenService } from '../support/services';
import { evidence, open, others } from '../support/ui';

/**
 * Repeats "search for the prefix, delete the first match" until the search finds nothing. Only items whose own name starts
 * with the prefix are matched, also if the search finds others.
 */
async function removeAll(
  page: Page, url: string, search: (page: Page) => Locator, matches: (page: Page) => Locator, remove: (first: Locator) => Promise<void>,
): Promise<void> {
  const empty = page.locator('main').getByText(/matches( the search)?\.|are no .* yet|No .* yet\./);
  for (let i = 0; i < 100; i++) {
    await open(page, url);
    await search(page).fill(prefix);
    // The list after the search: nothing, or only rows that contain what was searched.
    await expect(async () => {
      const rows = page.locator('table.rows tbody tr, ul.tiles > li, ul.svc-services > li');
      const all = await rows.count();
      expect(all === 0 ? await empty.count() : await rows.filter({ hasText: prefix }).count()).toBe(all === 0 ? 1 : all);
    }).toPass();
    if ((await matches(page).count()) === 0) return;
    await remove(matches(page).first());
  }
  throw new Error(`Still items of this run at ${url} after 100 deletions.`);
}

const ours = new RegExp(`^${prefix}( |$)`);

async function confirmDelete(page: Page): Promise<void> {
  await page.getByRole('alertdialog').getByRole('button', { name: 'Delete', exact: true }).click();
}

test('remove the services', async ({ page }) => {
  await removeAll(page, '/services', (p) => p.getByLabel('Search by name'),
    (p) => p.locator('ul.svc-services > li a.svc-name').filter({ hasText: ours }),
    async (link) => {
      await link.click();
      await expect(page.locator('div.svc[data-interactive="true"] .svc-header h1')).toContainText(prefix);
      await deleteOpenService(page);
    });
});

test('remove the songs', async ({ page }) => {
  await removeAll(page, '/songs', searchBox,
    (p) => p.locator('table.rows td[data-label="Title"] a').filter({ hasText: ours }),
    async (link) => {
      await link.click();
      await expect(page.getByRole('textbox', { name: 'Title' })).toHaveValue(ours);
      await page.getByRole('button', { name: 'Delete', exact: true }).click();
      await confirmDelete(page);
      await expect(page.getByText('The song is deleted.')).toBeVisible();
    });
});

test('remove the themes', async ({ page }) => {
  await removeAll(page, '/themes', searchBox,
    (p) => p.locator('ul.tiles a.tile-name').filter({ hasText: ours }),
    async (link) => {
      await link.click();
      await expect(page.locator('#theme-name')).toHaveValue(ours);
      await page.getByRole('button', { name: 'Delete', exact: true }).click();
      await confirmDelete(page);
      await expect(page.getByText('The theme is deleted.')).toBeVisible();
    });
});

test('remove the media', async ({ page }) => {
  await removeAll(page, '/media', searchBox,
    (p) => p.locator('ul.tiles > li').filter({ has: p.locator('.tile-name', { hasText: ours }) }),
    async (tile) => {
      const name = (await tile.locator('.tile-name').textContent())!.trim();
      await tile.getByRole('button', { name: `Delete ${name}`, exact: true }).click();
      await confirmDelete(page);
      await expect(page.getByText(`"${name}" is deleted.`)).toBeVisible();
    });
});

test('remove the Bibles', async ({ page }) => {
  await removeAll(page, '/bibles', searchBox,
    (p) => p.locator('table.rows tbody tr').filter({ has: p.locator('td[data-label="Name"]', { hasText: ours }) }),
    async (row) => {
      const name = (await row.locator('td[data-label="Name"]').textContent())!.trim();
      await row.getByRole('button', { name: `Delete ${name}`, exact: true }).click();
      await confirmDelete(page);
      await expect(page.getByText(`"${name}" is deleted.`)).toBeVisible();
    });
});

test('remove the accounts', async ({ page }) => {
  await open(page, '/users');
  await expect(page.locator('table tbody tr').first()).toBeVisible();
  const labels = await page.getByRole('button', { name: new RegExp(`^Delete ${emailPrefix}`) }).evaluateAll((buttons) =>
    buttons.map((button) => button.getAttribute('aria-label')!));
  for (const label of labels) await deleteAccount(page, label.slice('Delete '.length));
  await open(page, '/users');
  await expect(page.locator('table tbody tr').first()).toBeVisible();
  await expect(page.locator('table tbody tr').filter({ hasText: emailPrefix })).toHaveCount(0);
});

test('revoke the API keys', async ({ page }) => {
  await open(page, '/api-keys');
  await expect(page.locator('table.rows').or(page.getByText('There are no keys yet.'))).toBeVisible();
  const keys = page.getByRole('button', { name: new RegExp(`^Revoke ${prefix} `) });
  while ((await keys.count()) > 0) {
    const before = await keys.count();
    await keys.first().click();
    await page.getByRole('alertdialog').getByRole('button', { name: 'Revoke' }).click();
    await expect(keys).toHaveCount(before - 1);
  }
});

// Devices cannot be deleted, only revoked; the unused codes expire by themselves.
test('revoke the devices and show that nothing of the run is left', async ({ page }) => {
  await open(page, '/devices');
  await searchBox(page).fill(prefix);
  const active = page.getByRole('button', { name: new RegExp(`^Revoke ${prefix} `) });
  while ((await active.count()) > 0) {
    const before = await active.count();
    await active.first().click();
    await page.getByRole('alertdialog').getByRole('button', { name: 'Revoke' }).click();
    await expect(active).toHaveCount(before - 1);
  }

  for (const url of ['/songs', '/media']) {
    await open(page, url);
    await searchBox(page).fill(runId);
    await expect(page.getByText(/matches the search\./)).toBeVisible();
    await evidence(page, `cleanup-nothing-left-in${url.replace('/', '-')}`, undefined, [others(page)]);
  }
  await open(page, '/services');
  await page.getByLabel('Search by name').fill(prefix);
  await expect(page.getByText('No service matches.')).toBeVisible();
  await evidence(page, 'cleanup-nothing-left-in-services', undefined, [others(page)]);
});
