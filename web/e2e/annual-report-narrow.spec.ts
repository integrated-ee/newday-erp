import { expect, test } from '@playwright/test';

// docs/specs/annual-report.md section 7 (#89) on a phone: with the prior year beside the current one the statements are
// wider than the window, so each table scrolls in its own box and the page itself never scrolls sideways.

test.use({ timezoneId: 'Europe/Tallinn', viewport: { width: 390, height: 844 } });

test('two amount columns scroll in the table, not in the page', async ({ page }) => {
  await page.request.post('/api/__reset', { headers: { Authorization: 'Bearer dev:admin@dev' } });
  await page.clock.setFixedTime(new Date('2027-03-15T10:00:00Z'));
  await page.addInitScript(() => window.localStorage.setItem('newday.locale', 'en'));
  await page.goto('/');
  await page.getByRole('button', { name: /admin@dev/ }).click();
  await expect(page.getByRole('heading', { level: 1 }).first()).toBeVisible();
  await page.goto('/annual-report');
  await page.getByRole('tab', { name: 'Comparatives' }).click();
  await page.getByRole('textbox', { name: 'Cash', exact: true }).fill('900');
  await page.getByRole('textbox', { name: 'Share capital', exact: true }).fill('900');
  await page.getByRole('button', { name: 'Save comparatives' }).click();
  await expect(page.getByText('The comparatives are saved.')).toBeVisible();

  await page.getByRole('tab', { name: 'Statements' }).click();
  await expect(page.getByRole('table', { name: 'Income statement' }).getByRole('columnheader')).toHaveCount(3);

  expect(await page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth)).toBeLessThanOrEqual(0);
});
