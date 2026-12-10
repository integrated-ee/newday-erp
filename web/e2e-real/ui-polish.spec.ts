import { randomUUID } from 'node:crypto';
import { expect, test, type APIRequestContext } from '@playwright/test';
import { openSection, rest, servers, signInUi, tallinnDate, unique, useEnglish, webToken } from './support';

// docs/specs/ui-polish.md on the real stack: the party-scoped Applies to picker of Record payment (U37, #267; the mock
// has no payments) and the setup a consultant reads behind a posting (U42, U46). Each test makes its own records;
// numbers are read from the answers, never assumed.

test.use({ locale: 'en-GB', timezoneId: 'Europe/Tallinn', viewport: { width: 1440, height: 900 } });

test.beforeEach(async ({ page }) => {
  await useEnglish(page);
});

interface CommandAnswer {
  steps: { numbers: { value: string }[] }[];
}

async function command(request: APIRequestContext, token: string, name: string, input: Record<string, unknown>): Promise<CommandAnswer> {
  const { server } = servers();
  const response = await request.post(`${server}/commands/${name}`, { headers: rest(token), data: JSON.stringify({ commandId: randomUUID(), ...input }) });
  expect(response.ok(), `${name} must commit; got ${response.status()}: ${await response.text()}`).toBe(true);
  return (await response.json()) as CommandAnswer;
}

async function customer(request: APIRequestContext, token: string, name: string): Promise<string> {
  const id = randomUUID();
  await command(request, token, 'customer.create', { customerId: id, name, postingGroup: 'DOMESTIC', paymentTermsDays: 14, vatTreatment: 'domestic' });
  return id;
}

async function invoice(request: APIRequestContext, token: string, customerId: string): Promise<string> {
  const answer = await command(request, token, 'sales.post-invoice', {
    customerId,
    postingDate: tallinnDate(),
    lines: [{ description: 'Consulting', quantity: 1, unitPrice: 100, productGroup: 'SERVICES', taxCategory: 'STANDARD' }],
  });
  const no = answer.steps[0]?.numbers[0]?.value;
  expect(no, 'the invoice must draw a number').toMatch(/^SI-\d+$/);
  return no!;
}

test('U37: paying customer A, the Applies to picker never offers customer B\'s invoices', async ({ page, browser, request }) => {
  const token = await webToken(browser, request);
  const nameA = unique('Picker A OÜ');
  const a = await customer(request, token, nameA);
  const b = await customer(request, token, unique('Picker B OÜ'));
  const ofA = await invoice(request, token, a);
  const ofB = await invoice(request, token, b);

  await signInUi(page, 'accountant@dev');
  await page.goto('/views/payment.receive');
  await page.getByRole('combobox', { name: 'Customer' }).fill(nameA);
  await page.getByRole('option', { name: new RegExp(nameA) }).click();
  await page.getByRole('button', { name: 'Add line' }).click();

  const requests: string[] = [];
  page.on('request', (r) => {
    if (r.url().includes('/lookup/open-item')) requests.push(r.url());
  });
  await page.getByRole('combobox', { name: /^Document no\./ }).first().fill('SI');

  await expect(page.getByRole('option', { name: new RegExp(`^${ofA}\\b`) })).toBeVisible();
  await expect(page.getByRole('option', { name: new RegExp(`^${ofB}\\b`) })).toHaveCount(0);
  expect(requests.length, 'the picker must ask the server').toBeGreaterThan(0);
  expect(requests.every((url) => new URL(url).searchParams.get('partyId') === a), `every open-item search carries partyId=${a}: ${requests.join(', ')}`).toBe(true);
});

test('U42, U46: the admin reads the posting setup and the next invoice number', async ({ page, browser, request }) => {
  const token = await webToken(browser, request);
  const last = await invoice(request, token, await customer(request, token, unique('Setup reader OÜ')));
  const next = `SI-${Number(last.slice(3)) + 1}`;

  await signInUi(page, 'admin@dev');
  const nav = page.getByRole('navigation', { name: 'Main' });
  await openSection(page, 'Setup'); // RN60 (#365)
  await nav.getByRole('link', { name: 'General posting setup' }).click();
  const row = page.getByRole('row').filter({ hasText: 'DOMESTIC' }).filter({ hasText: 'SERVICES' });
  await expect(row).toContainText('3000');

  await nav.getByRole('link', { name: 'Number series' }).click();
  const si = page.getByRole('row').filter({ has: page.getByRole('gridcell', { name: 'SI', exact: true }) });
  await expect(si).toContainText(last);
  await expect(si).toContainText(next);
});
