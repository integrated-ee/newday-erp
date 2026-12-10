import { screen, waitFor, within } from '@testing-library/react';
import type { ExplainedEntry, Explanation, ExplainTarget, RecordData, RecordMeta } from '../contracts/types';
import { fakeClient } from '../test/fixtures';
import {
  allRecords,
  commandLabel,
  customerMeta,
  customerRecord,
  documentExplanation,
  documentTarget,
  explainName,
  invoiceEntry,
  invoiceMeta,
  invoiceRecord,
  invoiceRow,
  receivableLine,
  recordCommands,
  recordQueries,
  revenueLine,
} from '../test/recordFixtures';
import { renderIn } from '../test/render';
import { RecordView } from './RecordView';
import type { RecordViewProps } from './types';

// Review fixes for the record view (#118): the journal section of a document must page like the explain
// panel and say when it failed, and a related list's money header names the currency of its own rows.

type Client = ReturnType<typeof fakeClient>;

const sameTarget = (a: ExplainTarget, b: ExplainTarget) => JSON.stringify(a) === JSON.stringify(b);

function renderRecord(props: Partial<Omit<RecordViewProps, 'client'>> & { meta: RecordMeta; id: string; client: Client }) {
  const onAction = vi.fn();
  const onOpenRecord = vi.fn();
  const utils = renderIn(
    <RecordView
      companyId="co-1"
      records={allRecords}
      queries={recordQueries}
      commands={recordCommands}
      currency="EUR"
      commandLabel={commandLabel}
      onAction={onAction}
      onOpenRecord={onOpenRecord}
      today="2026-11-05"
      {...props}
    />,
  );
  return { onAction, onOpenRecord, ...utils };
}

function clientWith(records: RecordData[]): Client {
  const client = fakeClient();
  client.getRecord.mockImplementation(async (entity, id) => records.find((r) => r.entity === entity && r.id === id) ?? null);
  return client;
}

/** A second entry of SI-1 (e.g. a later rounding correction), sequence 25: 1200 debit 10.00, 3000 credit 10.00. */
const laterEntry: ExplainedEntry = {
  ...invoiceEntry,
  sequence: '25',
  description: 'Correction SI-1',
  amount: '0.00',
  lines: [
    { ...receivableLine, amount: '10.00', debit: '10.00' },
    { ...revenueLine, amount: '-10.00', credit: '10.00' },
  ],
  command: { ...invoiceEntry.command, commandId: '66666666-6666-4666-8666-666666666666' },
};

describe('RecordView review: paging the journal entries of a document', () => {
  it('"Show more entries" in Journal entries loads the page after the last sequence and appends it', async () => {
    // [SCENARIO] Review finding on #118: a document's explanation is paged (maxEntries), so a long document
    // was silently cut off after the first page - the journal section showed part of the posting as if it
    // were all of it. When the explanation says truncated, the section offers "Show more entries", asks for
    // the page after the last listed sequence (17) and adds it below the first, like the explain panel.
    const firstPage: Explanation = { ...documentExplanation, entryCount: 2, truncated: true };
    const secondPage: Explanation = { ...documentExplanation, entryCount: 2, truncated: false, entries: [laterEntry] };
    const client = clientWith([invoiceRecord]);
    client.explain.mockImplementation(async (target, _companyId, page) => {
      if (!sameTarget(target, documentTarget)) return null;
      return page?.after === '17' ? secondPage : firstPage;
    });
    const { user } = renderRecord({ meta: invoiceMeta, id: 'SI-1', client });

    expect(await screen.findByRole('heading', { name: 'Journal entries' })).toBeInTheDocument();
    await screen.findByRole('button', { name: explainName('account 2410', '72.00') });
    const more = await screen.findByRole('button', { name: 'Show more entries' });
    expect(more.closest('[role="dialog"]'), 'the journal section offers it, not an explain panel').toBeNull();

    await user.click(more);

    await waitFor(() =>
      expect(client.explain.mock.calls.some(([t, c, p]) => sameTarget(t, documentTarget) && c === 'co-1' && p?.after === '17')).toBe(true),
    );
    expect(await screen.findByRole('button', { name: explainName('account 1200', '10.00') })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: explainName('account 3000', '10.00') })).toBeInTheDocument();
    // The first page is still there: appended, not replaced.
    expect(screen.getByRole('button', { name: explainName('account 1200', '372.00') })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: explainName('account 2410', '72.00') })).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByRole('button', { name: 'Show more entries' })).not.toBeInTheDocument());
  });

  it('a complete explanation offers no "Show more entries"', async () => {
    // [SCENARIO] Review finding on #118: the button appears only when there is more to load.
    const client = clientWith([invoiceRecord]);
    client.explain.mockImplementation(async (target) => (sameTarget(target, documentTarget) ? documentExplanation : null));
    renderRecord({ meta: invoiceMeta, id: 'SI-1', client });
    await screen.findByRole('button', { name: explainName('account 2410', '72.00') });
    expect(screen.queryByRole('button', { name: 'Show more entries' })).not.toBeInTheDocument();
  });

  it('a failed document explanation says "Could not load the explanation." under Journal entries', async () => {
    // [SCENARIO] Review finding on #118: when the explain call fails the section must say so. Showing an
    // empty journal instead reads as "this invoice posted nothing", which is false and hides the outage.
    const client = clientWith([invoiceRecord]);
    client.explain.mockRejectedValue(new Error('network down'));
    renderRecord({ meta: invoiceMeta, id: 'SI-1', client });

    expect(await screen.findByRole('heading', { name: 'Journal entries' })).toBeInTheDocument();
    expect(await screen.findByText('Could not load the explanation.')).toBeInTheDocument();
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });
});

describe('RecordView review: the currency of a related list\'s money column', () => {
  /** Header texts of the table that holds the row containing `rowText`. */
  async function headersOfRowWith(rowText: RegExp) {
    const row = await screen.findByRole('row', { name: rowText });
    return within(row.closest('table')!)
      .getAllByRole('columnheader')
      .map((h) => h.textContent?.trim() ?? '');
  }

  const swedishCustomer: RecordData = { ...customerRecord, values: { ...customerRecord.values, currency: 'SEK' } };

  it('rows that carry a currency head the money column with it: "Total (USD)"', async () => {
    // [SCENARIO] Review finding on #118: the related rows are other records with their own amounts. When
    // the rows say their currency (USD), the header must say USD - naming any other currency mislabels
    // every amount in the column.
    const client = clientWith([swedishCustomer]);
    client.query.mockImplementation(async (name, _companyId, filter) =>
      name === 'sales.invoice-list' && filter?.['customerId'] === 'cust-1' ? [{ ...invoiceRow, currency: 'USD' }] : [],
    );
    renderRecord({ meta: customerMeta, id: 'cust-1', client });

    const headers = await headersOfRowWith(/SI-1/);
    expect(headers).toContain('Total (USD)');
    expect(headers.join(' ')).not.toMatch(/SEK|EUR/);
  });

  it('rows without a currency use the company currency, not the parent record\'s own currency value', async () => {
    // [SCENARIO] Review finding on #118: the parent's `currency` value (SEK here) describes the parent, not
    // the rows of another query. Rows that state no currency are in the company's base currency (the
    // `currency` prop, EUR), so the header is "Total (EUR)" and never "Total (SEK)".
    const client = clientWith([swedishCustomer]);
    client.query.mockImplementation(async (name, _companyId, filter) =>
      name === 'sales.invoice-list' && filter?.['customerId'] === 'cust-1' ? [invoiceRow] : [],
    );
    renderRecord({ meta: customerMeta, id: 'cust-1', client });

    const headers = await headersOfRowWith(/SI-1/);
    expect(headers).toContain('Total (EUR)');
    expect(headers.join(' ')).not.toContain('SEK');
  });

  it('a SEK invoice\'s credit memos without a currency are headed in the company currency', async () => {
    // [SCENARIO] Review finding on #118, on a document that has a currency field: the invoice's own SEK
    // labels the invoice's amounts; its related credit memo rows carry no currency, so their column is
    // in the company currency (EUR).
    const sekInvoice: RecordData = { ...invoiceRecord, values: { ...invoiceRecord.values, currency: 'SEK' } };
    const client = clientWith([sekInvoice]);
    client.query.mockImplementation(async (name, _companyId, filter) =>
      name === 'sales.credit-memo-list' && filter?.['invoiceId'] === 'SI-1'
        ? [{ id: 'SC-1', no: 'SC-1', postingDate: '2026-11-06', total: '372.00' }]
        : [],
    );
    renderRecord({ meta: invoiceMeta, id: 'SI-1', client });

    const headers = await headersOfRowWith(/SC-1/);
    expect(headers).toContain('Total (EUR)');
    expect(headers.join(' ')).not.toContain('SEK');
  });
});
