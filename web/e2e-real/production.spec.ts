import { randomUUID } from 'node:crypto';
import { expect, test, type APIRequestContext, type Page } from '@playwright/test';
import { openSection, rest, servers, signInUi, useEnglish, webToken } from './support';

// docs/specs/production-web.md (#517) PW136 on the real stack (Docker, the acceptance flow): a fresh company with the EE
// pack, manufacturing.md's G-STOCK items, TABLE's BOM and routing and STD-2026 active (set up over REST, as the person's
// own setup would be); then G-MO1 through the web (PW130's steps), the workers running; Work in progress shows MO-1's
// 86.63; Settle variances for November; MO-1's WIP 0.00, the record's Variances by type as MF86, and the trial balance's
// 1520 closing 0.00 with 4050 holding MF87's 86.63.
//
// The company runs on the EE pack's own manufacturing setup (orchestrator ruling on PW136, erratum PW-E12): 1520 WIP,
// every variance type on 4050 Tootmise hälbed, abnormal loss 4070, applied labour, machine and the overhead rules'
// absorption on 4400 capitalisation; the inventory posting setups and the series MO and MP. No account is created.
// G-STOCK's purchase receipts are stock receipts at the same unit costs here (the WIP and variance figures depend on
// the costs only). The dates are manufacturing.md's (November 2026), entered in the forms.

test.use({ locale: 'en-GB', timezoneId: 'Europe/Tallinn', viewport: { width: 1440, height: 900 } });

const SCOPES = [
  'openid', 'setup.admin', 'inventory.setup', 'manufacturing.setup', 'standard-cost.manage', 'standard-cost.activate', 'stock.post',
  'production.order', 'production.post', 'production.close', 'cost.adjust', 'reporting.read', 'ledger.post',
].join(' ');

const company = randomUUID();

async function command(request: APIRequestContext, token: string, name: string, input: Record<string, unknown>, companyId: string | null = company) {
  const response = await request.post(`${servers().server}/commands/${name}`, { headers: rest(token, companyId), data: JSON.stringify({ commandId: randomUUID(), ...input }) });
  expect(response.status(), `${name}: ${await response.text()}`).toBe(200);
  return response.json();
}

async function setUp(request: APIRequestContext, token: string) {
  await command(request, token, 'company.create', { companyId: company, name: `Production ${company.slice(0, 8)}`, registrationNo: '10000000', baseCurrency: 'EUR', country: 'EE', fiscalYearStart: '2026-01-01' }, null);
  // The EE pack brings the chart, the posting setups and manufacturing's setup (1520, 4050, 4070, 4400, series MO, MP).
  await command(request, token, 'countrypack.apply', { packCode: 'EE' });
  await command(request, token, 'location.create', { code: 'PLANT', name: 'Plant' });
  for (const [no, description, unit, productGroup, tracking, costingMethod] of [
    ['BOARD', 'Board', 'PCS', 'GOODS', 'none', 'standard'], ['SCREW', 'Screw', 'PCS', 'GOODS', 'none', 'average'],
    ['RESIN', 'Resin', 'KG', 'GOODS', 'lot', 'fifo'], ['TABLE', 'Table', 'PCS', 'PRODUCTS', 'lot', 'standard'],
  ] as const)
    await command(request, token, 'item.create', { no, description, unit, productGroup, tracking, costingMethod });
  await command(request, token, 'work-center.create', { code: 'CNC', name: 'CNC machining', rates: [{ validFrom: '2026-10-01', labourRate: 30, machineRate: 50 }] });
  await command(request, token, 'work-center.create', { code: 'ASSY', name: 'Assembly', rates: [{ validFrom: '2026-10-01', labourRate: 30, machineRate: 0 }, { validFrom: '2026-11-04', labourRate: 32, machineRate: 0 }] });
  await command(request, token, 'overhead-rule.set', { code: 'OH-CNC', validFrom: '2026-10-01', basis: 'work-center-hour', rate: 20, absorptionAccount: '4400', workCenterCode: 'CNC' });
  await command(request, token, 'overhead-rule.set', { code: 'MOH-T', validFrom: '2026-10-01', basis: 'material-percent', rate: 5, absorptionAccount: '4400', scope: { itemNo: 'TABLE' } });
  await command(request, token, 'bom.save-version', { itemNo: 'TABLE', versionCode: 'V1', validFrom: '2026-10-01', lines: [{ componentItemNo: 'BOARD', quantityPer: 4 }, { componentItemNo: 'SCREW', quantityPer: 16 }, { componentItemNo: 'RESIN', quantityPer: 0.5 }] });
  await command(request, token, 'bom.certify', { itemNo: 'TABLE', versionCode: 'V1' });
  await command(request, token, 'routing.save-version', {
    itemNo: 'TABLE', versionCode: 'V1', validFrom: '2026-10-01', standardLotSize: 10,
    operations: [{ operationNo: 10, workCenterCode: 'CNC', setupHours: 1.0, runHours: 0.2, crewSize: 1 }, { operationNo: 20, workCenterCode: 'ASSY', runHours: 0.5, crewSize: 1 }],
  });
  await command(request, token, 'routing.certify', { itemNo: 'TABLE', versionCode: 'V1' });
  await command(request, token, 'standard-cost.create-version', { code: 'STD-2026', description: 'Standard 2026', effectiveDate: '2026-11-01' });
  await command(request, token, 'standard-cost.set', { versionCode: 'STD-2026', itemNo: 'BOARD', elements: { material: 4.0 } });
  await command(request, token, 'standard-cost.set', { versionCode: 'STD-2026', itemNo: 'SCREW', elements: { material: 0.1 } });
  await command(request, token, 'standard-cost.set', { versionCode: 'STD-2026', itemNo: 'RESIN', elements: { material: 7.6 } });
  await command(request, token, 'standard-cost.roll-up', { versionCode: 'STD-2026', itemNos: ['TABLE'] });
  for (const itemNo of ['BOARD', 'TABLE']) await command(request, token, 'standard-cost.activate', { itemNo, versionCode: 'STD-2026', postingDate: '2026-11-01' });
  await command(request, token, 'stock.post-receipt', {
    postingDate: '2026-11-01', locationCode: 'PLANT',
    lines: [
      { itemNo: 'BOARD', quantity: 100, unitCost: 4.0 },
      { itemNo: 'RESIN', quantity: 10, unitCost: 8.0, lot: 'L-R1' },
      { itemNo: 'RESIN', quantity: 10, unitCost: 9.0, lot: 'L-R2' },
      { itemNo: 'SCREW', quantity: 1000, unitCost: 0.1 },
    ],
  });
}

async function fillDate(page: Page, label: string, ddmmyyyy: string) {
  await page.getByLabel(label).fill(ddmmyyyy);
  await page.getByLabel(label).press('Tab');
}

/** Opens an action of the record, sets its posting date and runs it; back on the record afterwards. */
async function act(page: Page, action: string, date: string, fill?: () => Promise<void>, submit = action) {
  await page.getByRole('button', { name: action, exact: true }).click();
  await expect(page.getByRole('heading', { level: 1, name: action })).toBeVisible();
  await fillDate(page, 'Posting date', date);
  if (fill) await fill();
  // The submit button carries the command's label (erratum PW-E22).
  await page.getByRole('button', { name: submit, exact: true }).last().click();
  await expect(page.getByRole('heading', { level: 1, name: /MO-1/ })).toBeVisible({ timeout: 30_000 });
}

test('PW136: G-MO1 through the web, WIP 86.63, settled to 0.00 with MF87 in the trial balance', async ({ page, browser, request }) => {
  test.setTimeout(240_000);
  const token = await webToken(browser, request, 'admin@dev', SCOPES);
  await setUp(request, token);
  await useEnglish(page);
  await page.addInitScript((id) => window.localStorage.setItem('newday.company', id), company);
  await signInUi(page, 'admin@dev');

  // PW130's steps with G-MO1's dates: MO-1 TABLE 10 created and released 2 Nov; MP-1 3 Nov; MP-2 4 Nov; MP-3 5 Nov.
  await openSection(page, 'Manufacturing');
  await page.getByRole('navigation', { name: 'Main' }).getByRole('link', { name: 'Production orders' }).click();
  await page.getByRole('link', { name: 'New production order' }).or(page.getByRole('button', { name: 'New production order' })).first().click();
  await expect(page.getByRole('heading', { level: 1, name: 'New production order' })).toBeVisible();
  await page.getByRole('combobox', { name: 'Item' }).fill('TABLE');
  await page.getByRole('option', { name: /^Table\b/ }).click();
  await page.getByRole('combobox', { name: 'Location', exact: true }).fill('PLANT');
  await page.getByRole('option', { name: /^Plant\b/ }).click();
  await page.getByLabel('Quantity').fill('10');
  await fillDate(page, 'Start date', '02.11.2026');
  await page.getByRole('button', { name: 'Create production order', exact: true }).last().click();
  await expect(page.getByRole('heading', { level: 1, name: /MO-1/ })).toBeVisible({ timeout: 30_000 });

  await act(page, 'Release', '02.11.2026', undefined, 'Release production order');
  await act(page, 'Post consumption', '03.11.2026', async () => {
    await page.getByLabel(/^Quantity, line 1/i).fill('42');
    await page.getByLabel(/^Quantity, line 2/i).fill('160');
    await page.getByLabel(/^Quantity, line 3/i).fill('5');
    await page.getByLabel(/^Lot, line 3/i).fill('L-R1');
  });
  await act(page, 'Post time', '04.11.2026', async () => {
    await page.getByLabel(/^Hours, line 1/i).fill('3.5');
    await page.getByLabel(/^Hours, line 2/i).fill('5.5');
  });
  await act(page, 'Post output', '05.11.2026', async () => {
    await page.getByLabel(/^Lot, line 1/i).fill('T-1');
  });

  // Work in progress: MO-1 86.63 (MF85/MF86), unless the variance worker already settled November (then 0.00 below).
  const wipOf = async () => {
    const rows = (await (await request.get(`${servers().server}/queries/production.wip?orderNo=MO-1`, { headers: rest(token, company) })).json()) as { orderNo: string; wip: string | number }[];
    return Number(rows.find((r) => r.orderNo === 'MO-1')?.wip ?? NaN);
  };
  await page.getByRole('navigation', { name: 'Main' }).getByRole('link', { name: 'Work in progress' }).click();
  // Wait for the WIP list itself: until it loads, the postings list (three MO-1 rows) is still on screen.
  await expect(page).toHaveURL(/production\.wip/);
  await expect(page.getByRole('row').filter({ hasText: 'MO-1' })).toHaveCount(1);
  const before = await wipOf();
  if (before !== 0) {
    expect(before).toBe(86.63);
    await expect(page.getByRole('row').filter({ hasText: 'MO-1' })).toContainText('86.63');
    await page.goto('/records/production-order/MO-1');
    await page.getByRole('button', { name: 'Settle variances', exact: true }).click();
    // The period is prefilled from variancesUnsettledFrom (PW79).
    await page.getByRole('button', { name: 'Settle production variances', exact: true }).last().click();
  }
  await expect.poll(wipOf, { timeout: 60_000 }).toBe(0);

  // The record's Variances by type as MF86.
  await page.goto('/records/production-order/MO-1');
  const variances = page.getByRole('table', { name: 'Variances by type' });
  for (const [type, amount] of [['Material usage', '8.00'], ['Material cost', '2.00'], ['Labour rate', '11.00'], ['Labour efficiency', '30.00'], ['Machine efficiency', '25.00'], ['Overhead', '10.63']] as const)
    await expect(variances.getByRole('row').filter({ hasText: type }).first()).toContainText(amount);

  // The trial balance (TB expands by account and keeps an account row when any cell is non-zero): 1520 moved in
  // November, so its row is there with closing balance 0.00; 4050 holds MF87's variances, 86.63 in all.
  await page.goto('/reports/run/TB?from=2026-11-01&to=2026-11-30');
  const row = (no: string) => page.getByRole('row').filter({ has: page.getByRole('rowheader', { name: new RegExp(`^${no}\\b`) }) });
  const closing = (no: string) => row(no).first().getByRole('cell').last();
  await expect(row('1520')).toHaveCount(1);
  await expect(closing('1520')).toHaveText(/^\s*0[.,]00\s*$/);
  await expect(closing('4050')).toHaveText(/^\s*86[.,]63\s*$/);
});
