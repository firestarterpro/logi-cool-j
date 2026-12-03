import { expect, test } from '@playwright/test';

const token = process.env.LOGICOOLJ_TEST_TOKEN ?? 'smoke-test-token';

test.afterAll(async ({ request }) => {
  await request.post('/api/shutdown', { headers: { Authorization: `Bearer ${token}` } }).catch(() => undefined);
});

test('rejects calls without the per-launch token', async ({ request }) => {
  expect((await request.get('/api/state')).status()).toBe(401);
  expect((await request.get('/api/state', { headers: { Authorization: `Bearer ${token}`, Origin: 'http://evil.example' } })).status()).toBe(403);
});

test('Home shows devices, provider health, privacy and offline state', async ({ page }) => {
  await page.goto(`/?token=${token}`);
  await expect(page.getByRole('heading', { name: 'Home' })).toBeVisible();
  await expect(page.getByText('MX Creative Keypad (simulated)')).toBeVisible();
  await expect(page.getByText('No outbound AI route is enabled')).toBeVisible();
  await expect(page.getByText('Loopback only')).toBeVisible();
  await expect(page.getByText('Provider health')).toBeVisible();
  await expect(page.getByText('Live')).toBeVisible();
});

test('MasterShell: stage, review, approve, run, result', async ({ page }) => {
  await page.goto(`/?token=${token}#/mastershell`);
  await page.getByText('Stage text manually').click();
  await page.getByLabel('Manual command text').fill('Write-Output hello');
  await page.getByLabel('Project for capture').selectOption('example-alpha');
  await page.getByRole('button', { name: 'Stage', exact: true }).click();

  const text = page.getByTestId('command-text');
  await expect(text).toHaveValue('Write-Output hello');
  await expect(page.getByTestId('approve-run')).toBeEnabled();

  // Editing voids the approval path: Approve & Run is disabled until the edit is saved.
  await text.fill('Write-Output hello world');
  await expect(page.getByTestId('approve-run')).toBeDisabled();
  await page.getByTestId('save-edit').click();
  await expect(page.getByText('rev 2')).toBeVisible();

  await page.getByTestId('approve-run').click();
  await expect(page.getByTestId('stdout')).toContainText('hello world', { timeout: 30_000 });
  await expect(page.getByText('exit 0')).toBeVisible();
  await expect(page.getByTestId('copy-result')).toBeVisible();
});

test('MasterShell: a staged command with no directory is blocked', async ({ page }) => {
  await page.goto(`/?token=${token}#/mastershell`);
  await page.getByText('Stage text manually').click();
  await page.getByLabel('Manual command text').fill('Get-Date');
  await page.getByRole('button', { name: 'Stage', exact: true }).click();
  await expect(page.getByTestId('blockers')).toContainText('unknown-directory');
  await expect(page.getByTestId('approve-run')).toBeDisabled();
});

test('Hardware preview is live and clickable', async ({ page }) => {
  await page.goto(`/?token=${token}#/hardware`);
  await expect(page.getByTestId('tile-0')).toBeVisible();
  await page.getByTestId('tile-2').click();
  await expect(page.getByText('selected tile 3')).toBeVisible();
  await page.getByRole('button', { name: 'Page ▶' }).click();
  await expect(page.getByRole('heading', { name: /Keypad · Tools/ })).toBeVisible();
});

test('Library search and Diagnostics recovery', async ({ page }) => {
  await page.goto(`/?token=${token}#/library`);
  await expect(page.getByTestId('lib-row').first()).toBeVisible();
  await page.getByTestId('lib-search').fill('morning');
  await expect(page.getByTestId('lib-row')).toHaveCount(2); // the action and its recipe
  await page.goto(`/?token=${token}#/diagnostics`);
  await page.getByTestId('recover-reload-profile').click();
  await expect(page.getByText(/Profile reloaded/)).toBeVisible();
});
