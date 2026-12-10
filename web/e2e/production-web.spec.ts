import { expect, test, type Page, type Request } from '@playwright/test';

// docs/specs/production-web.md (#517) section 13 against the mock API (npm run test:e2e): PW130 to PW135. The mock
// answers with the production views, records and canned simulations of the scenarios cited (the mock data gains the
// five production entries, "Tests that change"). Test-first: the mock data and the web arrive with the implementation.

async function resetMock(page: Page) {
  await page.request.post('/api/__reset', { headers: { Authorization: 'Bearer dev:admin@dev' } });
}

async function signIn(page: Page, user: string, heading = 'Queue') {
  await page.goto('/');
  await expect(page).toHaveURL(/\/signin$/);
  await page.getByRole('button', { name: new RegExp(user) }).click();
  await expect(page.getByRole('heading', { level: 1, name: heading })).toBeVisible();
}

/** Opens a sidebar section unless it is open (RN65). */
async function openSection(page: Page, name: string) {
  const heading = page.getByRole('navigation', { name: 'Main' }).getByRole('button', { name, exact: true });
  if ((await heading.getAttribute('aria-expanded')) !== 'true') await heading.click();
  await expect(heading).toHaveAttribute('aria-expanded', 'true');
}

/** Collects the bodies of executed (not simulated) commands of `name`. */
function executed(page: Page, name: string): unknown[] {
  const bodies: unknown[] = [];
  const re = new RegExp(`/commands/${name.replace(/\./g, '\\.')}$`);
  page.on('request', (request: Request) => {
    if (request.method() === 'POST' && re.test(new URL(request.url()).pathname)) bodies.push(request.postDataJSON());
  });
  return bodies;
}

/** The address never holds a name, only ids (PW130: "the address never holds a name"). */
async function expectNoNameInAddress(page: Page) {
  expect(decodeURIComponent(page.url())).not.toMatch(/Table|Laud|Tootmistellimus|Production order/);
}

/** Runs a record action; the form's submit button carries the command's label (erratum PW-E22). */
async function run(page: Page, action: string, formHeading: RegExp | string, submit = action) {
  await page.getByRole('button', { name: action, exact: true }).click();
  await expect(page.getByRole('heading', { level: 1, name: formHeading })).toBeVisible();
  // The form simulates (the simulation panel, a complementary landmark, shows), then executes and returns to the record.
  await expect(page.getByRole('complementary', { name: /Simulation|Preview/ })).toBeVisible();
  await page.getByRole('button', { name: submit, exact: true }).last().click();
  await expect(page.getByRole('heading', { level: 1, name: /MO-\d+/ })).toBeVisible();
  await expectNoNameInAddress(page);
}

test.beforeEach(async ({ page }) => {
  await resetMock(page);
  await page.addInitScript(() => window.localStorage.setItem('newday.locale', 'en'));
});

test('PW130: a production order from New to output through the web', async ({ page }) => {
  const create = executed(page, 'production.create-order');
  const output = executed(page, 'production.post-output');
  await signIn(page, 'admin@dev');

  await openSection(page, 'Manufacturing');
  await page.getByRole('navigation', { name: 'Main' }).getByRole('link', { name: 'Production orders' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Production orders' })).toBeVisible();
  await page.getByRole('link', { name: 'New production order' }).or(page.getByRole('button', { name: 'New production order' })).first().click();
  await expect(page.getByRole('heading', { level: 1, name: 'New production order' })).toBeVisible();

  await page.getByRole('combobox', { name: 'Item' }).fill('TABLE');
  await page.getByRole('option', { name: /^Table\b/ }).click(); // the item lookup's label is the description
  await page.getByLabel('Quantity').fill('10');
  await page.getByRole('button', { name: 'Create production order', exact: true }).last().click();
  await expect(page.getByRole('heading', { level: 1, name: /MO-1/ })).toBeVisible();
  await expect.poll(() => create.length).toBe(1);
  expect(create[0]).toMatchObject({ itemNo: 'TABLE', quantity: 10 });
  await expectNoNameInAddress(page);

  await run(page, 'Release', /Release/, 'Release production order');
  // PW25: Post consumption opens with the open component lines; keep them.
  await page.getByRole('button', { name: 'Post consumption', exact: true }).click();
  await expect(page.getByLabel('Quantity, line 1')).not.toHaveValue('');
  await page.getByRole('button', { name: 'Post consumption', exact: true }).last().click();
  await expect(page.getByRole('heading', { level: 1, name: /MO-1/ })).toBeVisible();

  await run(page, 'Post time', /Post time/);

  await page.getByRole('button', { name: 'Post output', exact: true }).click();
  await page.getByLabel(/^Lot, line 1/i).fill('T-1');
  await page.getByRole('button', { name: 'Post output', exact: true }).last().click();
  await expect(page.getByRole('heading', { level: 1, name: /MO-1/ })).toBeVisible();
  await expect.poll(() => output.length).toBe(1);
  expect((output[0] as { lines: { lot?: string }[] }).lines[0]!.lot).toBe('T-1');

  const postings = page.getByRole('region', { name: 'Postings' });
  await expect(postings.getByRole('row').filter({ hasText: /MP-\d+/ })).toHaveCount(3);
  await expectNoNameInAddress(page);
});

test('PW131: serial numbers and For unit are sent as a list and an object', async ({ page }) => {
  const consumption = executed(page, 'production.post-consumption');
  const output = executed(page, 'production.post-output');
  await signIn(page, 'admin@dev');
  await page.goto('/records/production-order/MO-10');

  await page.getByRole('button', { name: 'Post consumption', exact: true }).click();
  await page.getByLabel(/^Serial numbers, line 1/i).fill('C-1');
  // For unit's cells are tertiary: behind More line fields (PW73, PW110).
  await page.getByRole('button', { name: 'More line fields' }).click();
  await page.getByLabel(/^For unit: Serial number, line 1/i).fill('SN-1');
  await page.getByRole('combobox', { name: /^For unit: Item, line 1/i }).fill('MACHINE');
  await page.getByRole('option', { name: /^Machine\b/ }).click();
  await page.getByRole('button', { name: 'Post consumption', exact: true }).last().click();
  await expect.poll(() => consumption.length).toBe(1);
  const line = (consumption[0] as { lines: Record<string, unknown>[] }).lines.find((l) => l.serials !== undefined)!;
  expect(line.serials).toEqual(['C-1']);
  expect(line.forUnit).toEqual({ itemNo: 'MACHINE', serial: 'SN-1' });

  await page.getByRole('button', { name: 'Post output', exact: true }).click();
  await page.getByLabel(/^Serial numbers, line 1/i).fill('SN-1');
  await page.getByRole('button', { name: 'Post output', exact: true }).last().click();
  await expect.poll(() => output.length).toBe(1);
  expect((output[0] as { lines: { serials?: unknown }[] }).lines[0]!.serials).toEqual(['SN-1']);
});

test('PW132: the accountant reads production but is offered no production command', async ({ page }) => {
  await signIn(page, 'accountant@dev');
  await openSection(page, 'Manufacturing');
  const nav = page.getByRole('navigation', { name: 'Main' });
  await nav.getByRole('link', { name: 'Production orders' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Production orders' })).toBeVisible();
  await expect(page.getByRole('row').filter({ hasText: 'MO-1' }).first()).toBeVisible();
  await expect(page.getByRole('link', { name: 'New production order' })).toHaveCount(0);
  await expect(page.getByRole('button', { name: 'New production order' })).toHaveCount(0);

  for (const path of ['/records/production-order/MO-1', '/records/production-posting/MP-1']) {
    await page.goto(path);
    await expect(page.getByRole('heading', { level: 1, name: /M[OP]-1/ })).toBeVisible();
    for (const action of ['Release', 'Post consumption', 'Post output', 'Post time', 'Close', 'Reverse', 'Reserve material', 'Change'])
      await expect(page.getByRole('button', { name: action, exact: true })).toHaveCount(0);
  }

  await nav.getByRole('link', { name: 'Work in progress' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Work in progress' })).toBeVisible();

  await page.keyboard.press('Control+k');
  const palette = page.getByRole('dialog', { name: 'Command palette' });
  await palette.getByRole('combobox', { name: 'Type a command, view or company' }).fill('production');
  await expect(palette.getByRole('combobox')).toHaveValue('production');
  await expect(palette.getByRole('option', { name: 'Production orders' }).first()).toBeVisible();
  for (const command of ['New production order', 'Release', 'Post consumption', 'Post output', 'Post time', 'Close production order'])
    await expect(palette.getByRole('option', { name: new RegExp(`^${command}`) })).toHaveCount(0);
});

test('PW133: MO-86 in Estonian shows the shortage notice and Estonian grid headings', async ({ page }) => {
  await page.addInitScript(() => window.localStorage.setItem('newday.locale', 'et'));
  await signIn(page, 'admin@dev', 'Töölaud');
  await page.goto('/records/production-order/MO-86');
  await expect(page.locator('.notice-warning')).toContainText('Real 1 on puudu 28 kaupa COIL-1000.');
  await expect(page.getByRole('columnheader', { name: 'Kaup' }).first()).toBeVisible();
  // No English heading in any grid of the record.
  for (const english of ['Item', 'Expected quantity', 'Consumed', 'Reserved', 'Shortage', 'Operation', 'Work center'])
    await expect(page.getByRole('columnheader', { name: english, exact: true })).toHaveCount(0);
});

test("PW134: the costing method change shows its effect once the date is set and executes PW101's body", async ({ page }) => {
  const change = executed(page, 'item.change-costing-method');
  await page.addInitScript(() => window.localStorage.setItem('newday.locale', 'et'));
  await signIn(page, 'admin@dev', 'Töölaud');
  await page.goto('/records/item/GLUE');
  await page.getByRole('button', { name: 'Muuda kulumeetodit', exact: true }).click();
  const panel = page.getByRole('region', { name: 'Muutuse mõju' });
  await expect(panel).toBeVisible(); // the panel is there before the date is set, without rows
  await expect(panel.getByRole('row').filter({ hasText: 'PLANT' })).toHaveCount(0);
  await page.getByLabel('Kande kuupäev').fill('01.01.2027');
  await page.getByLabel('Kande kuupäev').press('Tab');
  await expect(panel.getByRole('row').filter({ hasText: 'PLANT' })).toContainText('50,00');
  await page.getByRole('combobox', { name: 'Ümberarvestuse konto' }).fill('2900');
  await page.getByRole('option', { name: /^2900\b/ }).click();
  await page.getByLabel('Põhjus').fill('material effect'); // the command requires a reason
  await page.getByRole('button', { name: 'Muuda kulumeetodit', exact: true }).last().click();
  await expect.poll(() => change.length).toBe(1);
  expect(change[0]).toMatchObject({ itemNo: 'GLUE', to: 'fifo', postingDate: '2027-01-01', restatementAccount: '2900' });
});

test('PW135: reversing MP-1 shows Reversed and no Reverse', async ({ page }) => {
  const reverse = executed(page, 'production.reverse-posting');
  await signIn(page, 'admin@dev');
  await page.goto('/records/production-posting/MP-1');
  await page.getByRole('button', { name: 'Reverse', exact: true }).click();
  await page.getByLabel('Reason').fill('wrong lot');
  await page.getByRole('button', { name: /Reverse/ }).last().click();
  await expect(page.getByRole('heading', { level: 1, name: /MP-1/ })).toBeVisible();
  await expect.poll(() => reverse.length).toBe(1);
  expect(reverse[0]).toMatchObject({ documentNo: 'MP-1' });
  await expect(page.getByText('Reversed', { exact: true }).first()).toBeVisible();
  await expect(page.getByRole('button', { name: 'Reverse', exact: true })).toHaveCount(0);
});
