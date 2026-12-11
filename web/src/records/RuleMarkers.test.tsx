import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen, within } from '@testing-library/react';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { ContractCatalog, Locale, RecordData, RecordMeta, RuleProviderMeta } from '../contracts/types';
import { RuleProvidersContext } from '../i18n/serverText';
import { fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { RecordView } from './RecordView';

// docs/specs/reservation-due-date-numbering-rules.md (#626 amendment), Model §4 "Record views" and "The data (#626)", on the
// REAL generated metadata (contracts/ui-metadata.json):
// - RDN16: on the production-order record, a component line whose `reservedByRule` is set shows "Reserved by rule: {title}" /
//   "Reserveeris reegel: {title}" under its reserved quantity (a cell marker, as the price-rule marker); a line with null
//   shows nothing; the title is the provider's in the UI language from the metadata's rules[].providers matched by slot
//   manufacturing.reserve-material AND name; the raw name when the metadata does not list it; a provider of the same name on
//   another slot is not used.
// - RDN58: the sales-invoice and purchase-invoice records show "Due date rule: {title}" / "Maksetähtaja reegel: {title}" under
//   the due date (a header-field marker) when `dueDateRule` is set (slot finance.due-date); nothing when it is null.
// The members are hidden ([Hidden]): never a column or a field of their own.
// The record shows the markers inside the RuleProvidersContext the app frame provides from the metadata (AppFrame.tsx).

const RESERVE = 'manufacturing.reserve-material';
const DUE = 'finance.due-date';

const RAW = parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')) as { rules?: { slot: string; providers?: unknown[] }[] };

const TOY_PRIORITY = { name: 'toy.priority', module: 'toy', labels: { en: 'Toy priority', et: 'Toy priority' } };
const TOY_MONTH_END = { name: 'toy.month-end', module: 'toy', labels: { en: 'Toy month end', et: 'Toy month end' } };
/** The same names on other slots, listed BEFORE the right slot in the metadata: a match by name alone would pick them. */
const WRONG_PRIORITY = { name: 'toy.priority', module: 'toy', labels: { en: 'Wrong slot title', et: 'Vale pesa pealkiri' } };
const WRONG_MONTH_END = { name: 'toy.month-end', module: 'toy', labels: { en: 'Wrong slot title', et: 'Vale pesa pealkiri' } };

/**
 * The real metadata with providers added per slot (as the toy modules of G-TOY-RES and G-TOY-DUE would register them),
 * adapted as the app adapts GET /contracts.
 */
function catalogWith(extra: Record<string, unknown[]>): ContractCatalog {
  const rules = (RAW.rules ?? []).map((rule) => (extra[rule.slot] ? { ...rule, providers: [...(rule.providers ?? []), ...extra[rule.slot]!] } : rule));
  return adaptCatalog({ ...(RAW as object), rules });
}

/** RDN10's / RDN50's world: the toys installed on their slots, and the same names on two other slots before them. */
const WORLD = catalogWith({ [RESERVE]: [TOY_PRIORITY], [DUE]: [TOY_MONTH_END], 'sales.price': [WRONG_PRIORITY], 'numbering.series': [WRONG_MONTH_END] });
/** The toys uninstalled: the metadata lists toy.priority and toy.month-end only on other slots. */
const UNINSTALLED = catalogWith({ 'sales.price': [WRONG_PRIORITY], 'numbering.series': [WRONG_MONTH_END] });

function meta(catalog: ContractCatalog, entity: string): RecordMeta {
  const m = (catalog.records ?? []).find((r) => r.entity === entity);
  if (!m) throw new Error(`the real metadata has no record ${entity}`);
  return m;
}

/** The innermost elements whose whole text is `text` (a marker may be one element or a few spans inside one). */
function shown(text: string): HTMLElement[] {
  const all = [...document.body.querySelectorAll<HTMLElement>('*')].filter((e) => e.textContent?.trim() === text);
  return all.filter((e) => ![...e.children].some((c) => c.textContent?.trim() === text));
}

async function show(catalog: ContractCatalog, entity: string, data: RecordData, heading: string, locale: Locale = 'en', providers?: readonly RuleProviderMeta[]) {
  const client = fakeClient();
  client.getRecord.mockImplementation(async () => data);
  renderIn(
    <RuleProvidersContext.Provider value={providers ?? catalog.ruleProviders ?? []}>
      <RecordView
        meta={meta(catalog, entity)}
        id={data.id}
        client={client}
        companyId="co-1"
        records={catalog.records ?? []}
        queries={catalog.queries}
        commands={catalog.commands}
        currency="EUR"
        commandLabel={(c) => c}
        onAction={vi.fn()}
        onOpenRecord={vi.fn()}
        today="2026-12-10"
      />
    </RuleProvidersContext.Provider>,
    locale,
  );
  await screen.findByRole('heading', { level: 1, name: heading });
}

// ==== the metadata ===========================================================================================================

describe('#626 the generated metadata carries the marker members, hidden', () => {
  it('production-order components have reservedByRule, hidden; sales-invoice and purchase-invoice have dueDateRule, hidden', () => {
    const components = meta(WORLD, 'production-order').fields.find((f) => f.name === 'components');
    const reservedByRule = components?.fields?.find((f) => f.name === 'reservedByRule');
    expect(reservedByRule, 'components[].reservedByRule').toBeDefined();
    expect(reservedByRule!.hints?.hidden).toBe(true);
    expect(reservedByRule!.required).toBe(false);
    for (const entity of ['sales-invoice', 'purchase-invoice']) {
      const dueDateRule = meta(WORLD, entity).fields.find((f) => f.name === 'dueDateRule');
      expect(dueDateRule, `${entity}.dueDateRule`).toBeDefined();
      expect(dueDateRule!.hints?.hidden).toBe(true);
      expect(dueDateRule!.required).toBe(false);
    }
  });

  it('the adapted catalogue lists the toys by slot (precondition of the scenarios)', () => {
    expect(WORLD.ruleProviders).toEqual(
      expect.arrayContaining([
        expect.objectContaining({ slot: RESERVE, name: 'toy.priority' }),
        expect.objectContaining({ slot: DUE, name: 'toy.month-end' }),
        expect.objectContaining({ slot: 'sales.price', name: 'toy.priority' }),
      ]),
    );
    const priority = WORLD.ruleProviders!.filter((p) => p.name === 'toy.priority');
    expect(priority[0]!.slot, 'the wrong slot comes first, so a match by name alone picks it').toBe('sales.price');
  });
});

// ==== RDN16 ==================================================================================================================

type Line = { lineNo: number; reserved: string; shortage: string; reservedByRule: string | null };

function order(no: string, lines: Line[]): RecordData {
  return {
    id: no,
    entity: 'production-order',
    stream: `manufacturing.production-order/co-1:${no}`,
    version: 3,
    values: {
      no,
      status: 'released',
      itemNo: 'BLANK',
      locationCode: 'PLANT',
      quantity: '10',
      startDate: '2026-12-08',
      dueDate: '2026-12-09',
      components: lines.map((l) => ({
        lineNo: l.lineNo,
        itemNo: 'COIL-1000',
        locationCode: 'PLANT',
        expectedQuantity: '30',
        consumedQuantity: '0',
        openQuantity: '30',
        reserved: l.reserved,
        shortage: l.shortage,
        value: '0.00',
        unplanned: false,
        reservedByRule: l.reservedByRule,
      })),
      operations: [],
      outputs: [],
    },
  };
}

/** RDN10 committed: MO-91 line 1 reserved 0 (held back), MO-92 line 1 reserved 30, both by toy.priority; line 2 built-in. */
const MO91 = order('MO-91', [
  { lineNo: 1, reserved: '0', shortage: '30', reservedByRule: 'toy.priority' },
  { lineNo: 2, reserved: '30', shortage: '0', reservedByRule: null },
]);
const MO92 = order('MO-92', [{ lineNo: 1, reserved: '30', shortage: '0', reservedByRule: 'toy.priority' }]);

/** The components grid, its header texts and the cells of the row of line `lineNo`. */
function componentRow(lineNo: number, reservedHeader: string): { reservedCell: HTMLElement; row: HTMLElement; headers: string[] } {
  const section = screen.getByRole('region', { name: /^(Components|Komponendid)$/ });
  const headers = within(section)
    .getAllByRole('columnheader')
    .map((h) => h.textContent?.trim() ?? '');
  const reservedAt = headers.findIndex((h) => h.startsWith(reservedHeader));
  expect(reservedAt, `the headers ${JSON.stringify(headers)} must have ${reservedHeader}`).toBeGreaterThanOrEqual(0);
  const rows = within(section)
    .getAllByRole('row')
    .filter((r) => within(r).queryAllByRole('columnheader').length === 0);
  const row = rows.find((r) => r.querySelectorAll('[role="gridcell"], [role="cell"], td')[0]?.textContent?.trim() === String(lineNo));
  expect(row, `line ${lineNo} is a row`).toBeDefined();
  const cells = [...row!.querySelectorAll<HTMLElement>('[role="gridcell"], [role="cell"], td')];
  return { reservedCell: cells[reservedAt]!, row: row!, headers };
}

describe('RDN16 the production order record shows Reserved by rule under the reserved quantity', () => {
  it.each([
    ['en', 'Reserved', 'Reserved by rule: Toy priority'],
    ['et', 'Reserveeritud', 'Reserveeris reegel: Toy priority'],
  ] as const)('%s: line 1 of MO-91 shows the marker under its reserved quantity; line 2 (null) shows nothing', async (locale, reserved, marker) => {
    await show(WORLD, 'production-order', MO91, 'MO-91', locale);

    const line1 = componentRow(1, reserved);
    expect(line1.reservedCell.textContent).toContain(marker);
    expect(line1.reservedCell.textContent).toMatch(/^\s*0/);
    const line2 = componentRow(2, reserved);
    expect(line2.row.textContent).not.toMatch(/Reserved by rule|Reserveeris reegel/);
    expect(shown(marker)).toHaveLength(1);
    // Hidden: never a column of its own, never the raw name.
    expect(line1.headers.some((h) => /rule|reegel/i.test(h))).toBe(false);
    expect(document.body.textContent).not.toContain('toy.priority');
  });

  it.each([
    ['en', 'Reserved', 'Reserved by rule: Toy priority'],
    ['et', 'Reserveeritud', 'Reserveeris reegel: Toy priority'],
  ] as const)('%s: line 1 of MO-92 (reserved 30) shows the marker', async (locale, reserved, marker) => {
    await show(WORLD, 'production-order', MO92, 'MO-92', locale);

    const line1 = componentRow(1, reserved);
    expect(line1.reservedCell.textContent).toContain(marker);
    expect(line1.reservedCell.textContent).toMatch(/30/);
  });

  it('the title is taken from the provider on slot manufacturing.reserve-material, never one of the same name on another slot', async () => {
    await show(WORLD, 'production-order', MO92, 'MO-92');

    expect(shown('Reserved by rule: Toy priority')).toHaveLength(1);
    expect(document.body.textContent).not.toContain('Wrong slot title');
  });

  it('with the metadata not listing toy.priority on the slot, the marker shows the raw name (en and et)', async () => {
    await show(UNINSTALLED, 'production-order', MO92, 'MO-92');
    expect(componentRow(1, 'Reserved').reservedCell.textContent).toContain('Reserved by rule: toy.priority');
    expect(document.body.textContent).not.toContain('Wrong slot title');
  });

  it('in Estonian an unlisted provider shows Reserveeris reegel with the raw name', async () => {
    await show(UNINSTALLED, 'production-order', MO92, 'MO-92', 'et');
    expect(componentRow(1, 'Reserveeritud').reservedCell.textContent).toContain('Reserveeris reegel: toy.priority');
    expect(document.body.textContent).not.toContain('Vale pesa pealkiri');
  });

  it('a shipped provider is titled in the UI language: manufacturing.reserve-none (RDN12)', async () => {
    const data = order('MO-91', [{ lineNo: 1, reserved: '0', shortage: '30', reservedByRule: 'manufacturing.reserve-none' }]);
    await show(WORLD, 'production-order', data, 'MO-91', 'et');
    expect(componentRow(1, 'Reserveeritud').reservedCell.textContent).toContain('Reserveeris reegel: Ära reserveeri automaatselt');
  });

  it('an order whose lines all have reservedByRule null shows no marker at all', async () => {
    const data = order('MO-93', [{ lineNo: 1, reserved: '30', shortage: '0', reservedByRule: null }]);
    await show(WORLD, 'production-order', data, 'MO-93');
    expect(document.body.textContent).not.toMatch(/Reserved by rule/);
  });
});

// ==== RDN58 ==================================================================================================================

function salesInvoice(no: string, dueDateRule: string | null): RecordData {
  return {
    id: no,
    entity: 'sales-invoice',
    stream: `sales.invoice/co-1:${no}`,
    version: 1,
    values: {
      number: no,
      status: 'posted',
      customer: { id: 'cust-c', label: 'Acme OÜ' },
      postingDate: '2026-11-05',
      documentDate: '2026-11-05',
      dueDate: dueDateRule ? '2026-11-30' : '2026-11-19',
      currency: 'EUR',
      lines: [],
      net: '350.00',
      tax: '84.00',
      total: '434.00',
      dueDateRule,
    },
  };
}

function purchaseInvoice(no: string, dueDateRule: string | null): RecordData {
  return {
    id: no,
    entity: 'purchase-invoice',
    stream: `purchasing.invoice/co-1:${no}`,
    version: 1,
    values: {
      number: no,
      status: 'posted',
      vendor: { id: 'vend-v', label: 'Paberimaailm OÜ' },
      vendorInvoiceNo: 'A-1001',
      postingDate: '2026-11-05',
      documentDate: '2026-11-03',
      dueDate: dueDateRule ? '2026-11-30' : '2026-11-17',
      currency: 'EUR',
      lines: [],
      net: '340.00',
      tax: '81.60',
      total: '421.60',
      dueDateRule,
    },
  };
}

/** The value element (dd) of the header term `term`. */
function valueOf(term: string): HTMLElement {
  const dt = screen.getAllByRole('term').find((t) => t.textContent?.trim() === term);
  expect(dt, `the record must show "${term}"`).toBeDefined();
  const dd = dt!.nextElementSibling as HTMLElement | null;
  expect(dd?.tagName).toBe('DD');
  return dd!;
}

/** The element showing `text` must sit in the due date's value, under the date. */
function expectUnderDueDate(dueDateTerm: string, text: string) {
  const markers = shown(text);
  expect(markers).toHaveLength(1);
  expect(markers[0]!.closest('dd')).toBe(valueOf(dueDateTerm));
}

describe('RDN58 the posted invoices show Due date rule under the due date', () => {
  it.each([
    ['en', 'sales-invoice', 'SI-1', 'Due date', 'Due date rule: Toy month end'],
    ['et', 'sales-invoice', 'SI-1', 'Maksetähtaeg', 'Maksetähtaja reegel: Toy month end'],
    ['en', 'purchase-invoice', 'PI-1', 'Due date', 'Due date rule: Toy month end'],
    ['et', 'purchase-invoice', 'PI-1', 'Maksetähtaeg', 'Maksetähtaja reegel: Toy month end'],
  ] as const)('%s: %s %s shows the marker under its due date', async (locale, entity, no, dueDateTerm, marker) => {
    const data = entity === 'sales-invoice' ? salesInvoice(no, 'toy.month-end') : purchaseInvoice(no, 'toy.month-end');
    await show(WORLD, entity, data, no, locale);

    expectUnderDueDate(dueDateTerm, marker);
    expect(valueOf(dueDateTerm).textContent).toMatch(/30/);
    expect(document.body.textContent).not.toContain('toy.month-end');
    expect(document.body.textContent).not.toContain('Wrong slot title');
    // Hidden: dueDateRule is not a field of its own.
    expect(screen.getAllByRole('term').some((t) => /rule|reegel/i.test(t.textContent ?? ''))).toBe(false);
  });

  it.each([
    ['sales-invoice', 'SI-1'],
    ['purchase-invoice', 'PI-1'],
  ] as const)("RDN41's %s %s (dueDateRule null) shows no marker", async (entity, no) => {
    const data = entity === 'sales-invoice' ? salesInvoice(no, null) : purchaseInvoice(no, null);
    await show(WORLD, entity, data, no);

    expect(valueOf('Due date').textContent).toMatch(/1[79]/);
    expect(document.body.textContent).not.toMatch(/Due date rule/);
  });

  it.each([
    ['sales-invoice', 'SI-1'],
    ['purchase-invoice', 'PI-1'],
  ] as const)('with the metadata not listing toy.month-end on finance.due-date, %s %s shows the raw name', async (entity, no) => {
    const data = entity === 'sales-invoice' ? salesInvoice(no, 'toy.month-end') : purchaseInvoice(no, 'toy.month-end');
    await show(UNINSTALLED, entity, data, no);

    expectUnderDueDate('Due date', 'Due date rule: toy.month-end');
    expect(document.body.textContent).not.toContain('Wrong slot title');
  });

  it('in Estonian an unlisted provider shows Maksetähtaja reegel with the raw name', async () => {
    await show(UNINSTALLED, 'purchase-invoice', purchaseInvoice('PI-1', 'toy.month-end'), 'PI-1', 'et');
    expectUnderDueDate('Maksetähtaeg', 'Maksetähtaja reegel: toy.month-end');
  });
});
