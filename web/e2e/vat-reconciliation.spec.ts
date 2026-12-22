import { expect, test, type Locator, type Page } from '@playwright/test';
import { KMD_OVER_THE_CAP_JSON, KMD_RECONCILES_JSON } from '../src/test/vatReconciliationFixtures.ts';

// docs/specs/standard-reports.md section 5, increment G (#95), against the mock API: what only a browser shows. The page
// is reached from Reports, fits a 320 px window (SRG11), marks a row that does not reconcile, prints the report with
// its verdict and without its form (SRG10), and says how long to wait for a busy server (SRG7).

test.use({ timezoneId: 'Europe/Tallinn' });

const KMD = '/reports/vat-reconciliation?returnCode=KMD&from=2026-11-01&to=2026-12-31';
const NOT_CONFIRMED = 'It is not confirmed that the return reconciles with the books.';

async function signIn(page: Page, locale: 'en' | 'et' = 'en') {
  await page.addInitScript((l) => window.localStorage.setItem('newday.locale', l), locale);
  await page.goto('/');
  await page.getByRole('button', { name: /admin@dev/ }).click();
  await expect(page.getByRole('heading', { level: 1 }).first()).toBeVisible();
}

const answer = (page: Page, json: string) => page.route('**/api/vat/reconciliation/**', (route) => route.fulfill({ status: 200, contentType: 'application/json', body: json }));

const figures = (page: Page) => page.getByRole('table', { name: 'VAT reconciliation' });

const sideways = (page: Page) => page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth);

test('SR70: from Reports to the reconciliation, a period and back', async ({ page }) => {
  await signIn(page);
  await page.goto('/reports');
  await page.getByRole('link', { name: 'VAT reconciliation' }).click();

  await expect(page).toHaveURL(/\/reports\/vat-reconciliation\?returnCode=KMD&from=\d{4}-\d{2}-01&to=\d{4}-\d{2}-\d{2}$/);
  await expect(figures(page)).toBeVisible();
  await expect(page.getByText(NOT_CONFIRMED)).toBeVisible();

  await figures(page).getByRole('link', { name: '2026-11-01 – 2026-11-30' }).first().click();
  await expect(page).toHaveURL(/\/vat-returns\/KMD\/2026-11-01$/);
  await page.goBack();
  await expect(figures(page)).toBeVisible();
});

for (const { locale, title, notConfirmed, lastColumn, fields } of [
  { locale: 'en', title: 'VAT reconciliation', notConfirmed: NOT_CONFIRMED, lastColumn: 'Reconciles', fields: ['Return', 'From', 'To'] },
  {
    locale: 'et',
    title: 'Käibemaksu võrdlus',
    notConfirmed: 'Pole kinnitatud, et deklaratsioon klapib raamatupidamisega.',
    lastColumn: 'Klapib',
    fields: ['Deklaratsioon', 'Alates', 'Kuni'],
  },
] as const) {
  test(`SRG11: at 320 px the tables scroll in their own boxes, and the verdict is in view (${locale})`, async ({ page }) => {
    await page.setViewportSize({ width: 320, height: 700 });
    await signIn(page, locale);
    await page.goto(KMD);
    const table = page.getByRole('table', { name: title });
    await expect(table).toBeVisible();

    expect(await sideways(page)).toBeLessThanOrEqual(0);
    const verdict = (await page.getByText(notConfirmed).boundingBox())!;
    expect(verdict.x).toBeGreaterThanOrEqual(0);
    expect(verdict.x + verdict.width).toBeLessThanOrEqual(320);

    // The last column can be reached: its box scrolls to it.
    const last = table.getByRole('columnheader', { name: lastColumn });
    await last.scrollIntoViewIfNeeded();
    await expect(last).toBeInViewport();
    for (const field of fields) {
      const box = (await page.getByLabel(field, { exact: true }).boundingBox())!;
      expect(box.x + box.width, field).toBeLessThanOrEqual(320);
    }
    expect(await sideways(page)).toBeLessThanOrEqual(0);
  });
}

/** What is painted behind and on a cell: a row can be marked on itself or on its cells. Empty for a row just replaced. */
const paintNow = (cell: Locator) =>
  cell.evaluate((td) => {
    const of = (element: Element) => {
      const style = getComputedStyle(element);
      return [style.backgroundColor, style.color, style.fontWeight, style.boxShadow, style.borderLeftColor].join('|');
    };
    return `${of(td)}/${of(td.parentElement!)}`;
  });

async function paint(cell: Locator): Promise<string> {
  let painted = '';
  await expect.poll(async () => (painted = await paintNow(cell))).toContain('rgb');
  return painted;
}

test('SR71: a row that does not reconcile is highlighted, and only that one', async ({ page }) => {
  await signIn(page);
  await page.goto(KMD);
  // The Booked cell, which holds no link of its own.
  const booked = (row: RegExp) => figures(page).getByRole('row', { name: row }).getByRole('cell').filter({ hasText: /^\d+\.\d\d$/ }).nth(2);
  await expect(figures(page)).toBeVisible();

  const failing = await paint(booked(/2026-11-30.*Output VAT/));
  const fine = await paint(booked(/2026-12-31.*Output VAT/));
  expect(failing).not.toBe(fine);

  await answer(page, KMD_RECONCILES_JSON);
  await page.getByRole('button', { name: 'Run', exact: true }).click();
  await expect(page.getByText('The return reconciles with the books.')).toBeVisible();
  await expect.poll(() => paintNow(booked(/2026-11-30.*Output VAT/))).toBe(fine);
});

test('SRG10: the printout has the return, the range, the verdict and the reason, not the form', async ({ page }) => {
  await signIn(page);
  await answer(page, KMD_OVER_THE_CAP_JSON);
  await page.goto(KMD);
  await expect(figures(page)).toBeVisible();

  await page.emulateMedia({ media: 'print' });

  await expect(page.getByText(NOT_CONFIRMED)).toBeVisible();
  await expect(page.getByText(/The ledger was not compared with the return/)).toBeVisible();
  await expect(page.getByText(/2026-11-01 – 2026-12-31/)).toBeVisible();
  await expect(figures(page)).toBeVisible();
  await expect(page.getByLabel('From', { exact: true })).toBeHidden();
  for (const button of ['Run', 'Print', 'Download CSV']) await expect(page.getByRole('button', { name: button, exact: true })).toBeHidden();
});

test('SRG7: a busy server, then Run', async ({ page }) => {
  await signIn(page);
  let asked = 0;
  await page.route('**/api/vat/reconciliation/**', async (route) => {
    asked += 1;
    if (asked > 1) return route.fallback();
    await route.fulfill({
      status: 503,
      contentType: 'application/json',
      headers: { 'Retry-After': '10' },
      body: JSON.stringify({ errors: [{ code: 'vat.reconciliation-busy', message: 'Busy.', field: null, rule: 'reconciliation-slots', suggestion: null, args: null }] }),
    });
  });
  await page.goto(KMD);

  await expect(page.getByRole('alert')).toContainText('Try again in 10 seconds.');
  expect(asked).toBe(1);
  await page.getByRole('button', { name: 'Run', exact: true }).click();
  await expect(figures(page)).toBeVisible();
  await expect(page.getByRole('alert')).toHaveCount(0);
});
