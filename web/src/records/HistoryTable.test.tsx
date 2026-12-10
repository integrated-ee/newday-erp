import { screen, within } from '@testing-library/react';
import type { Principal } from '../api/client';
import type { RecordChange, RecordHistory, RecordMeta } from '../contracts/types';
import { formatDateTime } from '../format/date';
import { commandLabel, customerHistory, customerMeta, invoiceMeta } from '../test/recordFixtures';
import { renderIn } from '../test/render';
import { HistoryTable } from './HistoryTable';
import { PrincipalProvider } from './principals';

// C2 / U3: "history shows actor, time, command, before and after". Villem supervises agents, so the
// history must say plainly when an agent made a change and for whom (visual language: agent work looks
// like normal work, marked only by a small "Agent" tag), and why it did it.

const dataRows = () => screen.getAllByRole('row').filter((row) => within(row).queryAllByRole('cell').length > 0);

describe('HistoryTable', () => {
  it('columns Version, When, Who, Command, Changes, Reason (slice-1-hardening H16)', () => {
    renderIn(<HistoryTable history={customerHistory} meta={customerMeta} commandLabel={commandLabel} />, 'en');
    const headers = within(screen.getByRole('table')).getAllByRole('columnheader').map((h) => h.textContent?.trim());
    expect(headers).toEqual(['Version', 'When', 'Who', 'Command', 'Changes', 'Reason']);
  });

  it('one row per change, oldest first, commands by label', () => {
    renderIn(<HistoryTable history={customerHistory} meta={customerMeta} commandLabel={commandLabel} />, 'en');
    const rows = dataRows();
    expect(rows).toHaveLength(2);
    expect(rows[0]).toHaveTextContent('Create customer');
    expect(rows[1]).toHaveTextContent('Change customer');
    expect(screen.queryByText('customer.update')).not.toBeInTheDocument();
  });

  it('a change shows "{field label}: {before} → {after}"', () => {
    renderIn(<HistoryTable history={customerHistory} meta={customerMeta} commandLabel={commandLabel} />, 'en');
    expect(dataRows()[1]).toHaveTextContent('Payment terms (days): 14 → 21');
  });

  it('an agent shows as the tag "Agent · intake" and "for accountant@dev"; the reason is shown', () => {
    renderIn(<HistoryTable history={customerHistory} meta={customerMeta} commandLabel={commandLabel} />, 'en');
    const row = dataRows()[1]!;
    expect(within(row).getByText('Agent · intake')).toBeInTheDocument();
    expect(row).toHaveTextContent('for accountant@dev');
    expect(row).toHaveTextContent('The signed contract says 21 days.');
  });

  it('a person shows as their id, with no agent tag', () => {
    renderIn(<HistoryTable history={customerHistory} meta={customerMeta} commandLabel={commandLabel} />, 'en');
    const row = dataRows()[0]!;
    expect(row).toHaveTextContent('accountant@dev');
    expect(within(row).queryByText(/Agent/)).not.toBeInTheDocument();
    expect(row).not.toHaveTextContent('for accountant@dev');
  });

  it('When is the date and time in the UI language', () => {
    renderIn(<HistoryTable history={customerHistory} meta={customerMeta} commandLabel={commandLabel} />, 'en');
    expect(dataRows()[1]).toHaveTextContent(formatDateTime('2026-11-04T14:40:00Z', 'en'));
  });

  it('the first change of a record shows its values, not "→"', () => {
    renderIn(<HistoryTable history={customerHistory} meta={customerMeta} commandLabel={commandLabel} />, 'en');
    const first = dataRows()[0]!;
    expect(first).toHaveTextContent('Name: Aknad ja Uksed AS');
    expect(first).toHaveTextContent('Payment terms (days): 14');
    expect(first.textContent).not.toContain('→');
  });

  // Changed for the slice-1 polish (History shows only what the record shows): this test used to expect
  // "Credit limit: 100 → 200" for `creditLimit`, a path that is not a field of customerMeta. Such paths
  // are now left out, so the test asserts that instead.
  it('values are formatted like the record\'s fields (money padded); a path that is not a record field is left out', () => {
    const history: RecordHistory = {
      record: 'sales.customer/cust-1',
      version: 3,
      changes: [
        { ...customerHistory.changes[0]!, fields: [{ field: 'name', before: null, after: 'Põhja Puit OÜ' }] },
        {
          ...customerHistory.changes[1]!,
          fields: [
            { field: 'balance', before: '0', after: '372' },
            { field: 'creditLimit', before: '100', after: '200' },
          ],
        },
      ],
    };
    renderIn(<HistoryTable history={history} meta={customerMeta} commandLabel={commandLabel} />, 'en');
    const row = dataRows()[1]!;
    expect(row).toHaveTextContent('Balance: 0.00 → 372.00');
    expect(row, 'creditLimit is not a field of the customer record, so it must not be listed').not.toHaveTextContent(/credit ?limit/i);
  });

  it('a change without a command is "Data migration"', () => {
    const history: RecordHistory = {
      record: 'sales.customer/cust-1',
      version: 1,
      changes: [{ ...customerHistory.changes[0]!, commandId: null, command: null, actor: null }],
    };
    renderIn(<HistoryTable history={history} meta={customerMeta} commandLabel={commandLabel} />, 'en');
    expect(dataRows()[0]).toHaveTextContent('Data migration');
  });

  it('no changes: "No changes yet."', () => {
    renderIn(<HistoryTable history={{ record: 'sales.customer/cust-9', version: 0, changes: [] }} meta={customerMeta} commandLabel={commandLabel} />, 'en');
    expect(screen.getByText('No changes yet.')).toBeInTheDocument();
  });

  it('Estonian: headers, field labels, "{name} nimel", date and time', () => {
    renderIn(<HistoryTable history={customerHistory} meta={customerMeta} commandLabel={commandLabel} />, 'et');
    const headers = within(screen.getByRole('table')).getAllByRole('columnheader').map((h) => h.textContent?.trim());
    expect(headers).toEqual(['Versioon', 'Millal', 'Kes', 'Käsk', 'Muudatused', 'Põhjus']);
    const row = dataRows()[1]!;
    expect(row).toHaveTextContent('Maksetähtaeg (päeva): 14 → 21');
    expect(row).toHaveTextContent('accountant@dev nimel');
    expect(row).toHaveTextContent(formatDateTime('2026-11-04T14:40:00Z', 'et'));
    expect(within(row).getByText('Agent · intake')).toBeInTheDocument();
  });

  it('Estonian empty and migration texts', () => {
    const { unmount } = renderIn(<HistoryTable history={{ record: 'sales.customer/cust-9', version: 0, changes: [] }} meta={customerMeta} commandLabel={commandLabel} />, 'et');
    expect(screen.getByText('Muudatusi veel pole.')).toBeInTheDocument();
    unmount();
    renderIn(
      <HistoryTable
        history={{ record: 'sales.customer/cust-1', version: 1, changes: [{ ...customerHistory.changes[0]!, commandId: null, command: null, actor: null }] }}
        meta={customerMeta}
        commandLabel={commandLabel}
      />,
      'et',
    );
    expect(dataRows()[0]).toHaveTextContent('Andmete ülekanne');
  });
});

// --- slice-1 polish: History shows only what the record shows ---------------------------------
// A change's `fields` are paths of the STORED state: a customer's `customerId` and `version`, a posted
// invoice's `invoice.no`, `invoice.lines`, ... A person reading History only knows the record as the
// record view shows it, so a change lists only fields whose top-level name is a visible field of the
// record type. Everything else is bookkeeping the person cannot relate to anything on screen.

/** The Changes cell (When, Who, Command, Changes, Reason) of a data row. */
const changesCell = (row: HTMLElement) => within(row).getAllByRole('cell')[4]!; // after Version, When, Who, Command (H16)

/** The posted invoice as its record metadata shows it: creditMemoNo is a field; there is no `invoice` field. */
const postedInvoiceMeta: RecordMeta = {
  ...invoiceMeta,
  fields: [...invoiceMeta.fields, { name: 'creditMemoNo', type: 'text', required: false, label: { en: 'Credit memo', et: 'Kreeditarve' } }],
};

const change = (partial: Partial<RecordChange> & Pick<RecordChange, 'fields'>): RecordChange => ({
  fromVersion: 0,
  toVersion: 1,
  commandId: '55555555-5555-4555-8555-555555555555',
  command: 'sales.post-invoice',
  actor: { id: 'accountant@dev', kind: 'person' },
  onBehalfOf: null,
  reason: null,
  at: '2026-11-05T09:00:00Z',
  events: [],
  ...partial,
});

const invoiceHistory: RecordHistory = {
  record: 'sales.invoice/SI-1',
  version: 2,
  changes: [
    change({
      fields: [
        { field: 'invoice.no', before: null, after: 'SI-1' },
        { field: 'invoice.lines', before: null, after: '[…]' },
        { field: 'invoice.customerId', before: null, after: 'cust-1' },
        { field: 'version', before: null, after: '1' },
      ],
    }),
    change({
      fromVersion: 1,
      toVersion: 2,
      command: 'sales.post-credit-memo',
      at: '2026-11-06T09:00:00Z',
      fields: [
        { field: 'creditMemoNo', before: null, after: 'SC-1' },
        { field: 'version', before: '1', after: '2' },
      ],
    }),
  ],
};

describe('HistoryTable: only fields the record shows', () => {
  it('posting an invoice: its stored-state paths (invoice.no, invoice.lines, …) are left out; the cell shows "—"', () => {
    // [SCENARIO] The posted invoice's state is stored under `invoice`, which is not a field of the record;
    // listing "Invoice.no: SI-1" would show a person a name that exists nowhere else on screen.
    renderIn(<HistoryTable history={invoiceHistory} meta={postedInvoiceMeta} commandLabel={commandLabel} />, 'en');
    const cell = changesCell(dataRows()[0]!);
    expect(cell.textContent?.trim(), 'a change with nothing the record shows must read "—"').toBe('—');
  });

  it('crediting an invoice shows "Credit memo: SC-1" and not the version', () => {
    renderIn(<HistoryTable history={invoiceHistory} meta={postedInvoiceMeta} commandLabel={commandLabel} />, 'en');
    const cell = changesCell(dataRows()[1]!);
    expect(cell, 'creditMemoNo is a record field and must be listed with its label').toHaveTextContent('Credit memo: SC-1');
    expect(cell, 'version is not a record field').not.toHaveTextContent(/version/i);
  });

  it('a customer change shows "Payment terms (days): 14 → 21" and no Version or Customer id line', () => {
    // [SCENARIO] customerId and version are in the stored customer but not on the customer record view.
    const history: RecordHistory = {
      record: 'sales.customer/cust-2',
      version: 2,
      changes: [
        {
          ...customerHistory.changes[0]!,
          fields: [
            { field: 'customerId', before: null, after: 'cust-2' },
            { field: 'name', before: null, after: 'Aknad ja Uksed AS' },
            { field: 'version', before: null, after: '1' },
          ],
        },
        {
          ...customerHistory.changes[1]!,
          fields: [
            { field: 'paymentTermsDays', before: '14', after: '21' },
            { field: 'version', before: '1', after: '2' },
          ],
        },
      ],
    };
    renderIn(<HistoryTable history={history} meta={customerMeta} commandLabel={commandLabel} />, 'en');
    const [created, changed] = dataRows().map(changesCell);
    expect(changed).toHaveTextContent('Payment terms (days): 14 → 21');
    expect(changed, 'version is not a field of the customer record').not.toHaveTextContent(/version/i);
    expect(created).toHaveTextContent('Name: Aknad ja Uksed AS');
    expect(created, 'customerId is not a field of the customer record').not.toHaveTextContent(/customer ?id/i);
    expect(created, 'version is not a field of the customer record').not.toHaveTextContent(/version/i);
    expect(created).not.toHaveTextContent('cust-2');
  });

  it('a hidden field of the record is left out', () => {
    // internalNote is a customer field with hints.hidden: the record view does not show it, so neither does History.
    const history: RecordHistory = {
      record: 'sales.customer/cust-2',
      version: 2,
      changes: [
        customerHistory.changes[0]!,
        {
          ...customerHistory.changes[1]!,
          fields: [
            { field: 'internalNote', before: null, after: 'do not show' },
            { field: 'paymentTermsDays', before: '14', after: '21' },
          ],
        },
      ],
    };
    renderIn(<HistoryTable history={history} meta={customerMeta} commandLabel={commandLabel} />, 'en');
    const cell = changesCell(dataRows()[1]!);
    expect(cell).toHaveTextContent('Payment terms (days): 14 → 21');
    expect(cell, 'a hidden field must not be listed').not.toHaveTextContent('do not show');
    expect(cell).not.toHaveTextContent(/internal ?note/i);
  });

  it('a nested path is kept when its top-level name is a record field (lines[0].quantity → lines)', () => {
    // The top-level name is the part before the first "." or "["; `lines` is a field of the invoice.
    const history: RecordHistory = {
      record: 'sales.invoice/SI-1',
      version: 1,
      changes: [change({ fields: [{ field: 'lines[0].quantity', before: null, after: '3' }] })],
    };
    renderIn(<HistoryTable history={history} meta={postedInvoiceMeta} commandLabel={commandLabel} />, 'en');
    expect(changesCell(dataRows()[0]!).textContent?.trim(), 'a change to a line of a shown field must be listed').not.toBe('—');
  });
});

describe('HistoryTable with a PrincipalProvider', () => {
  const principals: Principal[] = [
    { id: 'accountant@dev', kind: 'person', name: 'Accountant (dev)', email: 'accountant@dev', onBehalfOf: null },
    { id: 'intake', kind: 'agent', name: 'Intake', email: null, onBehalfOf: null },
  ];
  const resolve = async (id: string) => principals.find((p) => p.id === id) ?? null;

  it('"Who" shows names instead of ids: "Accountant (dev)" and "Agent · Intake for Accountant (dev)"', async () => {
    // [SCENARIO] Villem reads History to see who changed what; ids are not names.
    renderIn(
      <PrincipalProvider resolve={resolve}>
        <HistoryTable history={customerHistory} meta={customerMeta} commandLabel={commandLabel} />
      </PrincipalProvider>,
      'en',
    );
    expect(await screen.findByText('Agent · Intake')).toBeInTheDocument();
    const [created, changed] = dataRows();
    await within(created!).findByText('Accountant (dev)');
    await within(changed!).findByText(/for Accountant \(dev\)/);
    expect(within(changed!).getAllByRole('cell')[2]).toHaveTextContent('Agent · Intake for Accountant (dev)');
  });
});
