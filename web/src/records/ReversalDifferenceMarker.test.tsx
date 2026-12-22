import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen, waitFor, within } from '@testing-library/react';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { Locale, QueryMeta, RecordData, RecordMeta } from '../contracts/types';
import { fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { GridViewRenderer } from '../views/GridViewRenderer';
import { RecordView } from './RecordView';

// docs/specs/production-web.md PW138 (#910), on the REAL generated metadata (contracts/ui-metadata.json): the reversal
// difference of an order is in work in progress until the order is closed and that is costed, and says so wherever it is
// shown. It stands on the order record, in the order's unit costs on that page and in the work-in-progress list.

const CATALOG = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')) as object);

const TEXTS = {
  en: { term: 'Reversal difference', marker: 'Booked when the order is closed', closed: 'Not booked yet', amount: '4.00', negative: '-36.67', unitCosts: 'Unit costs' },
  et: { term: 'Tühistamise kuluvahe', marker: 'Konteeritakse tellimuse sulgemisel', closed: 'Veel konteerimata', amount: '4,00', negative: '-36,67', unitCosts: 'Ühikute omahind' },
} as const;

function record(entity: string): RecordMeta {
  const m = (CATALOG.records ?? []).find((r) => r.entity === entity);
  if (!m) throw new Error(`the real metadata has no record ${entity}`);
  return m;
}

function query(name: string): QueryMeta {
  const q = CATALOG.queries.find((c) => c.name === name);
  if (!q) throw new Error(`the real metadata has no query ${name}`);
  return q;
}

/** A minus sign and spaces as the test writes them, whatever characters the number format uses. */
const plain = (text: string | null | undefined) => (text ?? '').replace(/−/g, '-').replace(/[  ]/g, ' ').trim();

/** The innermost elements whose whole text is `text`. */
function shown(text: string): HTMLElement[] {
  const all = [...document.body.querySelectorAll<HTMLElement>('*')].filter((e) => plain(e.textContent) === text);
  return all.filter((e) => ![...e.children].some((c) => plain(c.textContent) === text));
}

/**
 * MF356's order: MP-2 put out 4 kits at 4.00 and was reversed from bought kits that cost 8.00; MP-5 put out 10. `pendingWip` is
 * its work in progress while a cost is pending: 4.00 just after the close, 0.00 when a later cost comes to the closed order.
 */
function order(status: string, reversalDifference: string, pendingWip?: string): RecordData {
  const wip = pendingWip ?? (status === 'closed' ? '0.00' : '4.00');
  return {
    id: 'MO-1',
    entity: 'production-order',
    stream: 'manufacturing.production-order/co-1:MO-1',
    version: 6,
    values: {
      no: 'MO-1',
      status,
      itemNo: 'KIT',
      locationCode: 'PLANT',
      quantity: '10',
      startDate: '2026-11-02',
      charged: '14.00',
      attributed: wip === '0.00' ? '14.00' : '10.00',
      wip,
      abnormalLoss: '0.00',
      reversalDifference,
      costPending: pendingWip !== undefined,
      components: [],
      operations: [],
      outputs: [],
    },
  };
}

function unit(documentNo: string, quantity: string, attributed: string, reversalDifference: string | null) {
  return {
    id: `MO-1:${documentNo}`,
    orderNo: 'MO-1',
    documentNo,
    postingDate: '2026-11-03',
    itemNo: 'KIT',
    lot: null,
    serial: null,
    quantity,
    direct: '0.00',
    shared: attributed,
    attributed,
    standard: null,
    variance: null,
    recognised: attributed,
    reversalDifference,
    reversedOn: reversalDifference === null ? null : '2026-11-06',
    onHand: reversalDifference === null,
    shipmentNo: null,
    customerName: null,
  };
}

async function showOrder(data: RecordData, locale: Locale, unitCosts: Record<string, unknown>[] = []) {
  const client = fakeClient();
  client.getRecord.mockImplementation(async () => data);
  client.query.mockImplementation(async (name) => (name === 'production.unit-costs' ? unitCosts : []));
  renderIn(
    <RecordView
      meta={record('production-order')}
      id={data.id}
      client={client}
      companyId="co-1"
      records={CATALOG.records ?? []}
      queries={CATALOG.queries}
      commands={CATALOG.commands}
      currency="EUR"
      commandLabel={(c) => c}
      onAction={vi.fn()}
      onOpenRecord={vi.fn()}
      today="2026-12-10"
    />,
    locale,
  );
  await screen.findByRole('heading', { level: 1, name: 'MO-1' });
}

/** The value element (dd) of the header term `term`. */
function valueOf(term: string): HTMLElement {
  const dt = screen.getAllByRole('term').find((t) => t.textContent?.trim() === term);
  expect(dt, `the record must show "${term}"`).toBeDefined();
  const dd = dt!.nextElementSibling as HTMLElement | null;
  expect(dd?.tagName).toBe('DD');
  return dd!;
}

/** The cell under the header that starts with `header`, in the body row that holds `text`. */
function cellOf(scope: HTMLElement, header: string, text: string): HTMLElement {
  const headers = within(scope)
    .getAllByRole('columnheader')
    .map((h) => plain(h.textContent));
  const at = headers.findIndex((h) => h.startsWith(header));
  expect(at, `the headers ${JSON.stringify(headers)} must have ${header}`).toBeGreaterThanOrEqual(0);
  const row = within(scope)
    .getAllByRole('row')
    .find((r) => within(r).queryAllByRole('columnheader').length === 0 && [...r.querySelectorAll('[role="gridcell"], [role="cell"], td')].some((c) => plain(c.textContent) === text));
  expect(row, `a row with ${text}`).toBeDefined();
  return [...row!.querySelectorAll<HTMLElement>('[role="gridcell"], [role="cell"], td')][at]!;
}

describe('PW138 the order record says when its reversal difference is booked', () => {
  it.each(['en', 'et'] as const)('%s: a released order shows the amount after Abnormal loss, with the marker under it', async (locale) => {
    const { term, marker, amount } = TEXTS[locale];
    await showOrder(order('released', '4.00'), locale);

    expect(plain(valueOf(term).textContent)).toContain(amount);
    const markers = shown(marker);
    expect(markers).toHaveLength(1);
    expect(markers[0]!.closest('dd')).toBe(valueOf(term));
    const terms = screen.getAllByRole('term').map((t) => t.textContent?.trim());
    expect(terms[terms.indexOf(term) - 1]).toBe(locale === 'en' ? 'Abnormal loss' : 'Ebatavalised tootmiskaod');
  });

  it.each(['en', 'et'] as const)('%s: a negative difference has the marker too', async (locale) => {
    const { term, marker, negative } = TEXTS[locale];
    await showOrder(order('released', '-36.67'), locale);

    expect(plain(valueOf(term).textContent)).toContain(negative);
    expect(shown(marker)).toHaveLength(1);
  });

  it.each(['en', 'et'] as const)('%s: a closed order that is still to be costed says that the amount is not booked yet', async (locale) => {
    const { term, marker, closed, amount } = TEXTS[locale];
    await showOrder(order('closed', '4.00', '4.00'), locale);

    expect(plain(valueOf(term).textContent)).toContain(amount);
    expect(shown(closed)).toHaveLength(1);
    expect(shown(closed)[0]!.closest('dd')).toBe(valueOf(term));
    expect(shown(marker)).toHaveLength(0);
  });

  it.each([
    ['closed', '4.00', undefined],
    ['closed, with a later cost pending,', '4.00', '0.00'],
    ['released', '0.00', undefined],
  ])('a %s order with %s shows the amount alone', async (state, value, pendingWip) => {
    await showOrder(order(state.startsWith('closed') ? 'closed' : state, value, pendingWip), 'en');

    expect(plain(valueOf(TEXTS.en.term).textContent)).toMatch(new RegExp(`^${value.replace('.', '\\.')}( EUR)?$`));
    expect(shown(TEXTS.en.marker)).toHaveLength(0);
    expect(shown(TEXTS.en.closed)).toHaveLength(0);
  });
});

describe('PW138 the unit costs on the order record', () => {
  it.each(['en', 'et'] as const)('%s: the marker stands under the reversed output of an open order, and only there', async (locale) => {
    const { term, marker, amount, unitCosts } = TEXTS[locale];
    await showOrder(order('released', '4.00'), locale, [unit('MP-2', '4', '0.00', '4.00'), unit('MP-5', '10', '10.00', null)]);

    const section = await screen.findByRole('region', { name: unitCosts });
    await within(section).findByText('MP-2');
    expect(plain(cellOf(section, term, 'MP-2').textContent)).toBe(amount + marker);
    expect(plain(cellOf(section, term, 'MP-5').textContent)).not.toContain(marker);
    // One in the header, one in the list.
    expect(shown(marker)).toHaveLength(2);
  });

  it.each([
    ['booked: the amount alone', undefined, '4.00'],
    ['still to be costed: not booked yet, as the order says', '4.00', '4.00Not booked yet'],
    ['with a later cost pending: the amount alone', '0.00', '4.00'],
  ])('a closed order, %s', async (_, pendingWip, text) => {
    await showOrder(order('closed', '4.00', pendingWip), 'en', [unit('MP-2', '4', '0.00', '4.00')]);

    const section = await screen.findByRole('region', { name: TEXTS.en.unitCosts });
    await within(section).findByText('MP-2');
    expect(plain(cellOf(section, TEXTS.en.term, 'MP-2').textContent)).toBe(text);
    expect(shown(TEXTS.en.marker)).toHaveLength(0);
  });
});

describe('PW138 the work-in-progress list', () => {
  const wip = (no: string, status: string, reversalDifference: string, pendingWip?: string) => ({
    id: no,
    orderNo: no,
    itemNo: 'KIT',
    description: 'Kit',
    status,
    charged: '14.00',
    attributed: '10.00',
    wip: pendingWip ?? (status === 'closed' ? '0.00' : '4.00'),
    reversalDifference,
    costPending: pendingWip !== undefined,
  });

  it.each(['en', 'et'] as const)('%s: the marker stands under a difference that is not booked, and only there', async (locale) => {
    const { term, marker, closed, amount } = TEXTS[locale];
    const client = fakeClient();
    client.query.mockResolvedValue([
      // Costed, and other costs stay in its work in progress: the difference itself is booked.
      { ...wip('MO-6', 'closed', '4.00'), wip: '228.00' },
      wip('MO-5', 'closed', '4.00', '0.00'),
      wip('MO-4', 'closed', '4.00', '4.00'),
      wip('MO-3', 'released', '4.00'),
      wip('MO-2', 'released', '0.00'),
      wip('MO-1', 'closed', '4.00'),
    ]);
    const onOpenRecord = vi.fn();
    const { user } = renderIn(
      <GridViewRenderer
        query={query('production.wip')}
        client={client}
        companyId="co-1"
        currency="EUR"
        records={CATALOG.records ?? []}
        commandLabel={(c) => c}
        onOpen={onOpenRecord}
        onOpenRecord={onOpenRecord}
      />,
      locale,
    );
    await screen.findByText('MO-3');

    expect(plain(cellOf(document.body, term, 'MO-3').textContent)).toBe(amount + marker);
    expect(plain(cellOf(document.body, term, 'MO-2').textContent)).toBe(locale === 'en' ? '0.00' : '0,00');
    expect(plain(cellOf(document.body, term, 'MO-1').textContent)).toBe(amount);
    expect(shown(marker)).toHaveLength(1);
    expect(plain(cellOf(document.body, term, 'MO-4').textContent)).toBe(amount + closed);
    expect(plain(cellOf(document.body, term, 'MO-5').textContent)).toBe(amount);
    expect(plain(cellOf(document.body, term, 'MO-6').textContent)).toBe(amount);
    // The status is shown by its label; the marker follows its value.
    expect(document.body.textContent).not.toContain('released');

    // The marker is no button: a click on it opens the row like the rest of the row does.
    await user.click(shown(marker)[0]!);
    await waitFor(() => expect(onOpenRecord).toHaveBeenCalled());
  });
});
