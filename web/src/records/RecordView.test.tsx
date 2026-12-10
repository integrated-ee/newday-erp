import { act, screen, waitFor, within } from '@testing-library/react';
import type { ExplainTarget, Explanation, Locale, RecordData, RecordMeta } from '../contracts/types';
import { deferred, fakeClient } from '../test/fixtures';
import {
  allRecords,
  balanceExplanation,
  balanceTarget,
  commandLabel,
  customerHistory,
  customerMeta,
  customerRecord,
  documentExplanation,
  documentTarget,
  explainName,
  invoiceMeta,
  invoiceRecord,
  invoiceRow,
  recordCommands,
  recordQueries,
  vatLineExplanation,
  vatLineTarget,
} from '../test/recordFixtures';
import { renderIn } from '../test/render';
import { RecordView } from './RecordView';
import type { RecordViewProps } from './types';

// U3 (a customer: fields, related invoices, History tab per C2), U5 (a posted invoice: any amount opens
// the explain panel) and U6 (the "Credit" action only while the invoice is posted). The record view is
// generated from the record type's metadata, so these tests use spec fixtures, not the mock's data.

type Client = ReturnType<typeof fakeClient>;

const sameTarget = (a: ExplainTarget, b: ExplainTarget) => JSON.stringify(a) === JSON.stringify(b);

function scriptedClient(records: RecordData[] = [customerRecord, invoiceRecord]): Client {
  const client = fakeClient();
  client.getRecord.mockImplementation(async (entity, id) => records.find((r) => r.entity === entity && r.id === id) ?? null);
  client.query.mockImplementation(async (name, _companyId, filter) =>
    name === 'sales.invoice-list' && filter?.['customerId'] === 'cust-1' ? [invoiceRow] : [],
  );
  const answers: [ExplainTarget, Explanation][] = [
    [balanceTarget, balanceExplanation],
    [documentTarget, documentExplanation],
    [vatLineTarget, vatLineExplanation],
  ];
  client.explain.mockImplementation(async (target) => answers.find(([t]) => sameTarget(t, target))?.[1] ?? null);
  client.history.mockImplementation(async () => customerHistory);
  return client;
}

function renderRecord(
  props: Partial<Omit<RecordViewProps, 'client'>> & { meta: RecordMeta; id: string; client?: Client },
  locale: Locale = 'en',
) {
  const client = props.client ?? scriptedClient();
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
      client={client}
    />,
    locale,
  );
  return { client, onAction, onOpenRecord, ...utils };
}

const settle = () => act(() => new Promise<void>((r) => setTimeout(r, 30)));

/** The <dd> after the <dt> with this text. */
function definition(term: string): HTMLElement | null {
  const dt = screen.queryAllByRole('term').find((t) => t.textContent?.trim() === term);
  return (dt?.nextElementSibling as HTMLElement | null | undefined) ?? null;
}

/** Terms of the Details tab's definition list (the header's facts may be a <dl> of their own). */
const detailTerms = () =>
  within(screen.getByRole('tabpanel', { name: 'Details' }))
    .queryAllByRole('term')
    .map((t) => t.textContent?.trim());

describe('RecordView: loading and missing records', () => {
  it('shows "Loading…" until the record arrives, then the record; asks for it in the company', async () => {
    const client = scriptedClient();
    const pending = deferred<RecordData | null>();
    client.getRecord.mockReturnValueOnce(pending.promise);
    renderRecord({ meta: customerMeta, id: 'cust-1', client });
    expect(screen.getByText('Loading…')).toBeInTheDocument();
    expect(client.getRecord).toHaveBeenCalledWith('customer', 'cust-1', 'co-1');
    await act(async () => pending.resolve(customerRecord));
    expect(await screen.findByRole('heading', { level: 1, name: 'Põhja Puit OÜ' })).toBeInTheDocument();
    expect(screen.queryByText('Loading…')).not.toBeInTheDocument();
  });

  it('a record that does not exist: "This record does not exist."', async () => {
    renderRecord({ meta: customerMeta, id: 'cust-404' });
    expect(await screen.findByText('This record does not exist.')).toBeInTheDocument();
  });

  it('Estonian: "Sellist kirjet pole."', async () => {
    renderRecord({ meta: customerMeta, id: 'cust-404' }, 'et');
    expect(await screen.findByText('Sellist kirjet pole.')).toBeInTheDocument();
  });

  it('a failed load: "Could not load the record."', async () => {
    const client = scriptedClient();
    client.getRecord.mockRejectedValue(new Error('network down'));
    renderRecord({ meta: customerMeta, id: 'cust-1', client });
    expect(await screen.findByText('Could not load the record.')).toBeInTheDocument();
  });
});

describe('RecordView: header (U3)', () => {
  it('customer: kind, title as h1, primary fields as facts', async () => {
    renderRecord({ meta: customerMeta, id: 'cust-1' });
    expect(await screen.findByRole('heading', { level: 1, name: 'Põhja Puit OÜ' })).toBeInTheDocument();
    expect(screen.getByText('Customer', { exact: true })).toBeInTheDocument();
    expect(screen.getByText('Registration number')).toBeInTheDocument();
    expect(screen.getByText('12345678')).toBeInTheDocument();
    expect(screen.getByText('Payment terms (days)')).toBeInTheDocument();
    expect(screen.getByText('14')).toBeInTheDocument();
    expect(screen.getByText('EE100000001')).toBeInTheDocument();
  });

  it('an empty primary value in the header shows "—" (a customer without a registration number)', async () => {
    // [SCENARIO] The details list already shows "—" for an empty value; a header fact with a label and
    // nothing under it reads like a rendering fault, so the header says "—" too.
    const withoutRegNo: RecordData = { ...customerRecord, values: { ...customerRecord.values, registrationNumber: null } };
    renderRecord({ meta: customerMeta, id: 'cust-1', client: scriptedClient([withoutRegNo, invoiceRecord]) });
    const heading = await screen.findByRole('heading', { level: 1, name: 'Põhja Puit OÜ' });
    const header = heading.closest('header');
    expect(header, 'the record header must be a <header>').not.toBeNull();
    const term = within(header!)
      .getAllByRole('term')
      .find((t) => t.textContent?.trim() === 'Registration number');
    expect(term, 'Registration number is a primary field and must be a header fact').toBeDefined();
    expect(term!.nextElementSibling?.textContent?.trim(), 'an empty header value must read "—"').toBe('—');
  });

  it('the balance is an explainable amount in the base currency', async () => {
    renderRecord({ meta: customerMeta, id: 'cust-1' });
    expect(await screen.findByRole('button', { name: explainName('Balance', '372.00') })).toHaveTextContent('372.00');
  });

  it('invoice: kind, number as h1, status tag with the option label, dates, explainable total', async () => {
    renderRecord({ meta: invoiceMeta, id: 'SI-1' });
    expect(await screen.findByRole('heading', { level: 1, name: 'SI-1' })).toBeInTheDocument();
    expect(screen.getByText('Sales invoice', { exact: true })).toBeInTheDocument();
    expect(screen.getAllByText('Posted').length).toBeGreaterThan(0);
    expect(screen.queryByText('posted')).not.toBeInTheDocument();
    expect(screen.getAllByText('2026-11-05').length).toBeGreaterThan(0);
    expect(screen.getAllByText('2026-11-19').length).toBeGreaterThan(0);
    expect(screen.getByRole('button', { name: explainName('Total', '372.00') })).toBeInTheDocument();
  });

  it('a reference to a record type is a link with its label that opens that record', async () => {
    const { user, onOpenRecord } = renderRecord({ meta: invoiceMeta, id: 'SI-1' });
    const link = await screen.findByRole('link', { name: 'Põhja Puit OÜ' });
    await user.click(link);
    expect(onOpenRecord).toHaveBeenCalledWith('customer', 'cust-1');
  });

  it('a reference to an entity without a record type is plain text', async () => {
    renderRecord({ meta: customerMeta, id: 'cust-1' });
    await screen.findByRole('heading', { level: 1, name: 'Põhja Puit OÜ' });
    expect(screen.getByText('DOMESTIC')).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'DOMESTIC' })).not.toBeInTheDocument();
  });

  it('Estonian: kind, status and dates in Estonian', async () => {
    renderRecord({ meta: invoiceMeta, id: 'SI-1' }, 'et');
    expect(await screen.findByRole('heading', { level: 1, name: 'SI-1' })).toBeInTheDocument();
    expect(screen.getByText('Müügiarve', { exact: true })).toBeInTheDocument();
    expect(screen.getAllByText('Kinnitatud').length).toBeGreaterThan(0);
    expect(screen.getAllByText('05.11.2026').length).toBeGreaterThan(0);
    expect(screen.queryByText('2026-11-05')).not.toBeInTheDocument();
  });
});

describe('RecordView: actions (U6)', () => {
  it('a posted invoice offers "Credit"; choosing it hands over the prefill (invoice number, today)', async () => {
    const { user, onAction } = renderRecord({ meta: invoiceMeta, id: 'SI-1' });
    await user.click(await screen.findByRole('button', { name: 'Credit' }));
    expect(onAction).toHaveBeenCalledTimes(1);
    const [action, prefill] = onAction.mock.calls[0]!;
    expect(action).toEqual(invoiceMeta.actions![0]);
    expect(prefill).toEqual({ invoiceNo: 'SI-1', postingDate: '2026-11-05' });
  });

  it('a credited invoice shows "Credited" and offers no "Credit" (it cannot be credited twice)', async () => {
    const credited = { ...invoiceRecord, values: { ...invoiceRecord.values, status: 'credited' } };
    renderRecord({ meta: invoiceMeta, id: 'SI-1', client: scriptedClient([credited]) });
    await screen.findByRole('heading', { level: 1, name: 'SI-1' });
    expect(screen.getAllByText('Credited').length).toBeGreaterThan(0);
    expect(screen.queryByRole('button', { name: 'Credit' })).not.toBeInTheDocument();
  });

  it('an action whose command is not available is not offered', async () => {
    renderRecord({ meta: invoiceMeta, id: 'SI-1', commands: [] });
    await screen.findByRole('heading', { level: 1, name: 'SI-1' });
    expect(screen.queryByRole('button', { name: 'Credit' })).not.toBeInTheDocument();
  });

  it('an action without its own label shows the command label', async () => {
    const meta: RecordMeta = { ...customerMeta, actions: [{ command: 'customer.update', prefill: { customerId: '$self' } }] };
    renderRecord({ meta, id: 'cust-1' });
    expect(await screen.findByRole('button', { name: 'Change customer' })).toBeInTheDocument();
  });

  it('"Edit" on a customer hands over the record\'s values and its version (optimistic concurrency)', async () => {
    const { user, onAction } = renderRecord({ meta: customerMeta, id: 'cust-1' });
    await user.click(await screen.findByRole('button', { name: 'Edit' }));
    const [, prefill] = onAction.mock.calls[0]!;
    expect(prefill).toMatchObject({
      customerId: { id: 'cust-1', label: 'Põhja Puit OÜ' },
      expectedVersion: 3,
      name: 'Põhja Puit OÜ',
      paymentTermsDays: '14',
      postingGroup: { id: 'DOMESTIC', label: 'DOMESTIC' },
    });
  });

  it('Estonian action label', async () => {
    renderRecord({ meta: invoiceMeta, id: 'SI-1' }, 'et');
    expect(await screen.findByRole('button', { name: 'Krediteeri' })).toBeInTheDocument();
  });
});

describe('RecordView: tabs and History (C2)', () => {
  it('a tablist "Record sections" with Details (selected) and History', async () => {
    renderRecord({ meta: customerMeta, id: 'cust-1' });
    const tablist = await screen.findByRole('tablist', { name: 'Record sections' });
    const tabs = within(tablist).getAllByRole('tab');
    expect(tabs.map((t) => t.textContent?.trim())).toEqual(['Details', 'History']);
    expect(tabs[0]).toHaveAttribute('aria-selected', 'true');
    expect(tabs[1]).toHaveAttribute('aria-selected', 'false');
  });

  it('arrow keys move between the tabs', async () => {
    const { user } = renderRecord({ meta: customerMeta, id: 'cust-1' });
    const details = await screen.findByRole('tab', { name: 'Details' });
    const history = screen.getByRole('tab', { name: 'History' });
    details.focus();
    await user.keyboard('{ArrowRight}');
    expect(history).toHaveFocus();
    await user.keyboard('{ArrowLeft}');
    expect(details).toHaveFocus();
  });

  it('no History tab when the record type has no history', async () => {
    renderRecord({ meta: { ...customerMeta, history: false }, id: 'cust-1' });
    await screen.findByRole('heading', { level: 1, name: 'Põhja Puit OÜ' });
    expect(screen.queryByRole('tab', { name: 'History' })).not.toBeInTheDocument();
  });

  it('loads the history only when the tab is first opened, from the record\'s stream', async () => {
    // History can be long; a person looking at the details should not pay for it.
    const { user, client } = renderRecord({ meta: customerMeta, id: 'cust-1' });
    await screen.findByRole('heading', { level: 1, name: 'Põhja Puit OÜ' });
    await settle();
    expect(client.history).not.toHaveBeenCalled();

    await user.click(screen.getByRole('tab', { name: 'History' }));
    expect(screen.getByRole('tab', { name: 'History' })).toHaveAttribute('aria-selected', 'true');
    await waitFor(() => expect(client.history).toHaveBeenCalledWith('sales.customer/cust-1', 'co-1'));
    expect(await screen.findByText('Agent · intake')).toBeInTheDocument();
    expect(screen.getByRole('row', { name: /Payment terms \(days\): 14 → 21/ })).toBeInTheDocument();

    await user.click(screen.getByRole('tab', { name: 'Details' }));
    await user.click(screen.getByRole('tab', { name: 'History' }));
    await settle();
    expect(client.history).toHaveBeenCalledTimes(1);
  });

  it('a failed history load: "Could not load the history."', async () => {
    const client = scriptedClient();
    client.history.mockRejectedValue(new Error('network down'));
    const { user } = renderRecord({ meta: customerMeta, id: 'cust-1', client });
    await user.click(await screen.findByRole('tab', { name: 'History' }));
    expect(await screen.findByText('Could not load the history.')).toBeInTheDocument();
  });

  it('Estonian tab names', async () => {
    renderRecord({ meta: customerMeta, id: 'cust-1' }, 'et');
    const tablist = await screen.findByRole('tablist', { name: 'Kirje osad' });
    expect(within(tablist).getAllByRole('tab').map((t) => t.textContent?.trim())).toEqual(['Andmed', 'Ajalugu']);
  });
});

describe('RecordView: details', () => {
  it('the other visible fields as a definition list; hidden fields and header facts are not repeated', async () => {
    renderRecord({ meta: customerMeta, id: 'cust-1' });
    await screen.findByRole('heading', { level: 1, name: 'Põhja Puit OÜ' });
    expect(definition('Address')).toHaveTextContent('Puidu 1, Tallinn');
    expect(definition('Posting group')).toHaveTextContent('DOMESTIC');
    expect(detailTerms()).toEqual(expect.arrayContaining(['Address', 'Posting group']));
    expect(detailTerms()).not.toContain('Internal note');
    expect(screen.queryByText('do not show')).not.toBeInTheDocument();
    expect(detailTerms()).not.toContain('Registration number');
  });

  it('invoice money fields are padded; the currency is shown', async () => {
    renderRecord({ meta: invoiceMeta, id: 'SI-1' });
    await screen.findByRole('heading', { level: 1, name: 'SI-1' });
    expect(definition('Currency')).toHaveTextContent('EUR');
    expect(definition('Net')).toHaveTextContent('300.00');
    expect(definition('VAT')).toHaveTextContent('72.00');
  });

  it('lines as a table captioned with the field label; quantity without trailing zeros, money padded, numbers right-aligned', async () => {
    renderRecord({ meta: invoiceMeta, id: 'SI-1' });
    const table = await screen.findByRole('table', { name: 'Lines' });
    const headers = within(table).getAllByRole('columnheader').map((h) => h.textContent?.trim() ?? '');
    expect(headers[0]).toMatch(/^Description/);
    expect(headers[1]).toMatch(/^Quantity/);
    expect(headers[2]).toMatch(/^Unit price/);
    const cells = within(within(table).getAllByRole('row')[1]!).getAllByRole('cell');
    expect(cells[0]).toHaveTextContent('Consulting');
    expect(cells[1]!.textContent?.trim()).toBe('3');
    expect(cells[2]!.textContent?.trim()).toBe('100.00');
    expect(cells[1]).toHaveAttribute('data-align', 'right');
    expect(cells[2]).toHaveAttribute('data-align', 'right');
    expect(within(table).queryByText('3.000')).not.toBeInTheDocument();
  });

  it('Estonian lines: decimal comma', async () => {
    renderRecord({ meta: invoiceMeta, id: 'SI-1' }, 'et');
    const table = await screen.findByRole('table', { name: 'Read' });
    expect(within(table).getByText('100,00')).toBeInTheDocument();
  });
});

describe('RecordView: journal entries of a document (U5, E2)', () => {
  it('explains the document by its number and shows its lines under "Journal entries"', async () => {
    const { client } = renderRecord({ meta: invoiceMeta, id: 'SI-1' });
    expect(await screen.findByRole('heading', { name: 'Journal entries' })).toBeInTheDocument();
    await waitFor(() => expect(client.explain.mock.calls.some(([t, c]) => sameTarget(t, documentTarget) && c === 'co-1')).toBe(true));
    const button = await screen.findByRole('button', { name: explainName('account 2410', '72.00') });
    const table = button.closest('table')!;
    const headers = within(table).getAllByRole('columnheader').map((h) => h.textContent?.trim());
    expect(headers).toEqual(['Account', 'Description', 'Debit (EUR)', 'Credit (EUR)']);
    expect(within(table).getByRole('button', { name: explainName('account 1200', '372.00') })).toBeInTheDocument();
    expect(within(table).getByRole('button', { name: explainName('account 3000', '300.00') })).toBeInTheDocument();
    // Zero amounts are not explainable buttons: there is nothing behind them.
    expect(within(table).getAllByRole('button')).toHaveLength(3);
  });

  it('a line amount opens the explain panel for that line, titled "{document}, account {account}"', async () => {
    const { user, client } = renderRecord({ meta: invoiceMeta, id: 'SI-1' });
    await user.click(await screen.findByRole('button', { name: explainName('account 2410', '72.00') }));
    const panel = await screen.findByRole('dialog', { name: 'Explain' });
    expect(within(panel).getByText('SI-1, account 2410')).toBeInTheDocument();
    await waitFor(() => expect(client.explain.mock.calls.some(([t]) => sameTarget(t, vatLineTarget))).toBe(true));
    const facts = await within(panel).findByRole('table', { name: 'How this line was made' });
    expect(facts).toHaveTextContent('STANDARD');
    expect(facts).toHaveTextContent('2025-07-01');
  });

  it('Estonian heading "Kanded"', async () => {
    renderRecord({ meta: invoiceMeta, id: 'SI-1' }, 'et');
    expect(await screen.findByRole('heading', { name: 'Kanded' })).toBeInTheDocument();
  });

  it('a record type without journal does not explain anything on open', async () => {
    const { client } = renderRecord({ meta: customerMeta, id: 'cust-1' });
    await screen.findByRole('heading', { level: 1, name: 'Põhja Puit OÜ' });
    await settle();
    expect(client.explain).not.toHaveBeenCalled();
    expect(screen.queryByRole('heading', { name: 'Journal entries' })).not.toBeInTheDocument();
  });
});

describe('RecordView: explaining the balance (E1)', () => {
  it('the balance opens the panel for the customer\'s balance; its source document opens the invoice', async () => {
    const { user, client, onOpenRecord } = renderRecord({ meta: customerMeta, id: 'cust-1' });
    await user.click(await screen.findByRole('button', { name: explainName('Balance', '372.00') }));
    const panel = await screen.findByRole('dialog', { name: 'Explain' });
    await waitFor(() => expect(client.explain.mock.calls.some(([t]) => sameTarget(t, balanceTarget))).toBe(true));
    await within(panel).findByText('Post sales invoice');
    const link = within(panel).queryByRole('link', { name: 'SI-1' }) ?? within(panel).getByRole('button', { name: 'SI-1' });
    await user.click(link);
    expect(onOpenRecord).toHaveBeenCalledWith('sales-invoice', 'SI-1');
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Explain' })).not.toBeInTheDocument());
  });
});

describe('RecordView: related lists (U3)', () => {
  it('lists the customer\'s invoices from the query filtered by the record id, under the related label', async () => {
    const { client } = renderRecord({ meta: customerMeta, id: 'cust-1' });
    expect(await screen.findByRole('heading', { name: 'Sales invoices' })).toBeInTheDocument();
    await waitFor(() => expect(client.query).toHaveBeenCalledWith('sales.invoice-list', 'co-1', { customerId: 'cust-1' }));
    const row = await screen.findByRole('row', { name: /SI-1/ });
    expect(row).toHaveTextContent('2026-11-19');
    const table = row.closest('table')!;
    const headers = within(table).getAllByRole('columnheader').map((h) => h.textContent?.trim() ?? '');
    expect(headers.map((h) => h.replace(/\s*\(EUR\)$/, ''))).toEqual(['No.', 'Date', 'Due date', 'Total', 'Status']);
  });

  it('activating a row opens that record', async () => {
    const { user, onOpenRecord } = renderRecord({ meta: customerMeta, id: 'cust-1' });
    const row = await screen.findByRole('row', { name: /SI-1/ });
    await user.click(within(row).getByText('2026-11-19'));
    expect(onOpenRecord).toHaveBeenCalledWith('sales-invoice', 'SI-1');
  });

  it('an explainable amount in a related row opens the panel, not the row', async () => {
    const { user, onOpenRecord, client } = renderRecord({ meta: customerMeta, id: 'cust-1' });
    const row = await screen.findByRole('row', { name: /SI-1/ });
    await user.click(within(row).getByRole('button', { name: explainName('Total', '372.00') }));
    expect(await screen.findByRole('dialog', { name: 'Explain' })).toBeInTheDocument();
    await waitFor(() => expect(client.explain.mock.calls.some(([t]) => sameTarget(t, documentTarget))).toBe(true));
    expect(onOpenRecord).not.toHaveBeenCalledWith('sales-invoice', 'SI-1');
  });
});
