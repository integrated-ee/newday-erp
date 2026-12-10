import { expect, test, type Page } from '@playwright/test';

// Against the mock API (npm run test:e2e):
//   #221 lists offer the form that creates their rows: Sales invoices → New sales invoice (the designed
//        sales.invoice form); Customers keeps Create customer.
//   #222 the date shortcut t on a sales invoice's Posting date; the New sales invoice form fits beside the
//        Simulation panel at 1440 / 1280 / 1000 px without a horizontal page scrollbar; and the #218
//        regression: the Tax category picker of a line shows every option in full, inside the viewport.
// The browser runs in Europe/Tallinn at 23:30 UTC on 9 Nov 2026 = 01:30 on 10 Nov there, so "today" is
// 2026-11-10 in the company's zone, not the UTC date.

test.use({ timezoneId: 'Europe/Tallinn' });

const NOW = new Date('2026-11-09T23:30:00Z');
const TODAY = '2026-11-10';

async function resetMock(page: Page) {
  await page.request.post('/api/__reset', { headers: { Authorization: 'Bearer dev:admin@dev' } });
}

async function signIn(page: Page, user = 'admin@dev') {
  await page.goto('/');
  await expect(page).toHaveURL(/\/signin$/);
  await page.getByRole('button', { name: new RegExp(user) }).click();
  await expect(page.locator('h1.page-title')).toBeVisible();
}

const createButton = (page: Page, name: string) =>
  page.getByRole('link', { name, exact: true }).or(page.getByRole('button', { name, exact: true }));

async function openInvoiceForm(page: Page) {
  await page.goto('/views/sales.invoice');
  await expect(page.getByRole('heading', { level: 1, name: 'New sales invoice' })).toBeVisible();
  await expect(page.locator('.lines-grid')).toBeVisible();
}

test.beforeEach(async ({ page }) => {
  await resetMock(page);
  await page.clock.setFixedTime(NOW);
  await page.addInitScript(() => window.localStorage.setItem('newday.locale', 'en'));
});

test.describe('#221 lists offer their create form', () => {
  test('Sales invoices shows New sales invoice, which opens the designed invoice form', async ({ page }) => {
    await signIn(page);
    await page.goto('/views/sales.invoice-list');
    await expect(page.getByRole('heading', { level: 1, name: 'Sales invoices' })).toBeVisible();

    const button = createButton(page, 'New sales invoice');
    await expect(button).toBeVisible();
    await expect(createButton(page, 'Post sales invoice')).toHaveCount(0);
    await button.click();

    await expect(page).toHaveURL(/\/views\/sales\.invoice$/);
    await expect(page.getByRole('heading', { level: 1, name: 'New sales invoice' })).toBeVisible();
    // The designed form, not the generated one: it has the Simulation panel and the invoice lines section.
    await expect(page.getByRole('complementary', { name: /Simulation/ })).toBeVisible();
    await expect(page.getByText('Invoice lines', { exact: true })).toBeVisible();
  });

  test('in Estonian the button is Uus müügiarve', async ({ page }) => {
    await page.addInitScript(() => window.localStorage.setItem('newday.locale', 'et'));
    await signIn(page);
    await page.goto('/views/sales.invoice-list');
    await expect(page.getByRole('heading', { level: 1, name: 'Müügiarved' })).toBeVisible();
    await expect(createButton(page, 'Uus müügiarve')).toBeVisible();
  });

  test('Customers still shows Create customer, and not the invoice form', async ({ page }) => {
    await signIn(page);
    await page.goto('/views/customer.list');
    await expect(page.getByRole('heading', { level: 1, name: 'Customers' })).toBeVisible();
    await expect(createButton(page, 'Create customer')).toBeVisible();
    await expect(createButton(page, 'New sales invoice')).toHaveCount(0);
    await createButton(page, 'Create customer').click();
    await expect(page.getByRole('heading', { level: 1, name: 'Create customer' })).toBeVisible();
  });
});

test.describe('#222 date shortcuts', () => {
  test('t on Posting date shows today in the company zone and the simulation receives the ISO date', async ({ page }) => {
    const simulated: unknown[] = [];
    page.on('request', (request) => {
      if (request.method() === 'POST' && /\/commands\/sales\.post-invoice\/simulate$/.test(request.url())) {
        simulated.push(request.postDataJSON());
      }
    });
    await signIn(page);
    await openInvoiceForm(page);

    const postingDate = page.getByLabel('Posting date');
    await postingDate.fill('t');
    await postingDate.press('Tab');
    await expect(postingDate).toHaveValue(TODAY);
    await expect(postingDate).not.toHaveAttribute('aria-invalid', 'true');

    // Fill the rest so the form simulates; the command carries the ISO date, not "t".
    await page.getByRole('combobox', { name: 'Customer' }).fill('Põhja');
    await page.getByRole('option', { name: /Põhja Puit OÜ/ }).click();
    await page.getByLabel('Description, line 1').fill('Consulting');
    await page.getByLabel('Quantity, line 1').fill('1');
    await page.getByLabel('Unit price, line 1').fill('100');
    await page.getByRole('combobox', { name: 'Product posting group, line 1' }).fill('SERV');
    await page.getByRole('option', { name: /SERVICES/ }).click();
    await page.getByRole('combobox', { name: 'Tax category, line 1' }).fill('STAN');
    await page.getByRole('option', { name: /STANDARD/ }).click();

    await expect.poll(() => simulated.length).toBeGreaterThan(0);
    const last = simulated.at(-1) as { postingDate?: unknown };
    expect(last.postingDate).toBe(TODAY);
  });

  test('+1 on Posting date in Estonian shows tomorrow as dd.mm.yyyy', async ({ page }) => {
    await page.addInitScript(() => window.localStorage.setItem('newday.locale', 'et'));
    await signIn(page);
    await page.goto('/views/sales.invoice');
    const postingDate = page.getByLabel('Kande kuupäev');
    await postingDate.fill('+1');
    await postingDate.press('Enter');
    await expect(postingDate).toHaveValue('11.11.2026');
  });
});

for (const width of [1440, 1280, 1000]) {
  test.describe(`#222 New sales invoice layout at ${width}px`, () => {
    test.use({ viewport: { width, height: 900 } });

    test('the lines table fits in the form column, not under the Simulation panel; no horizontal page scroll', async ({ page }) => {
      await signIn(page);
      await openInvoiceForm(page);

      const main = await page.locator('.form-main').boundingBox();
      const table = await page.locator('.lines-grid').boundingBox();
      expect(main, 'form column').not.toBeNull();
      expect(table, 'lines table').not.toBeNull();
      expect(table!.x + table!.width, 'lines table right edge ≤ form column right edge').toBeLessThanOrEqual(main!.x + main!.width + 0.5);

      const preview = await page.locator('aside.preview').boundingBox();
      // #239 review M3: at 1440 and 1280 the Simulation panel stays beside the form (the description wraps
      // instead of widening the table); at 1000 it may wrap below.
      if (width >= 1280) expect(preview!.x, 'the Simulation panel is beside the form').toBeGreaterThan(main!.x + main!.width - 0.5);
      if (preview && preview.x > main!.x) {
        // Side by side: the table must stop before the panel starts.
        expect(table!.x + table!.width, 'lines table right edge ≤ Simulation panel left edge').toBeLessThanOrEqual(preview.x + 0.5);
      }

      const scroll = await page.evaluate(() => ({ scrollWidth: document.documentElement.scrollWidth, clientWidth: document.documentElement.clientWidth }));
      expect(scroll.scrollWidth, 'no horizontal page scrollbar').toBeLessThanOrEqual(scroll.clientWidth);
    });

    test('#218: the Tax category picker of a line shows every option in full, inside the viewport', async ({ page }) => {
      await signIn(page);
      await openInvoiceForm(page);

      const taxCategory = page.getByRole('combobox', { name: 'Tax category, line 1' });
      await taxCategory.scrollIntoViewIfNeeded();
      await taxCategory.focus();
      await taxCategory.press('ArrowDown');
      const options = page.locator('.lookup-list .lookup-option');
      await expect(options.first()).toBeVisible();
      // Every tax category the mock serves (STANDARD, ACCOMMODATION, REDUCED-9, ZERO).
      await expect(options).toHaveCount(4);

      const clipped = await options.evaluateAll((items) =>
        items.filter((item) => item.scrollWidth > item.clientWidth).map((item) => `${item.textContent} (${item.scrollWidth} > ${item.clientWidth})`),
      );
      expect(clipped, 'options whose text does not fit').toEqual([]);

      const list = await page.locator('.lookup-list').boundingBox();
      const viewport = page.viewportSize()!;
      expect(list, 'the open list').not.toBeNull();
      expect(list!.x, 'list left edge in the viewport').toBeGreaterThanOrEqual(0);
      expect(list!.x + list!.width, 'list right edge in the viewport').toBeLessThanOrEqual(viewport.width);
      expect(list!.y, 'list top edge in the viewport').toBeGreaterThanOrEqual(0);
      expect(list!.y + list!.height, 'list bottom edge in the viewport').toBeLessThanOrEqual(viewport.height);

      const scroll = await page.evaluate(() => ({ scrollWidth: document.documentElement.scrollWidth, clientWidth: document.documentElement.clientWidth }));
      expect(scroll.scrollWidth, 'the open list adds no horizontal page scrollbar').toBeLessThanOrEqual(scroll.clientWidth);
    });
  });
}
