import { screen, waitFor, within } from '@testing-library/react';
import type { CommandMeta, RecordAction, RecordHistory, RecordMeta } from '../contracts/types';
import { commandIdField, fakeClient } from '../test/fixtures';
import {
  allRecords,
  commandLabel,
  customerHistory,
  customerMeta,
  customerRecord,
  invoiceMeta,
  invoiceRecord,
  invoiceRow,
  recordCommands,
  recordQueries,
} from '../test/recordFixtures';
import { renderIn } from '../test/render';
import { HistoryTable } from './HistoryTable';
import { lockedFieldsFor } from './recordModel';
import { RecordView } from './RecordView';

// docs/specs/slice-1-hardening.md H14 (a record's related list loads further pages, #232) and
// H15-H17 (#233): History rows show their version, and a record type that can be restored offers
// "Restore this version" on every row but the current one, which opens the module's restore command
// prefilled with the record, that row's version and the current version.

/** customer.restore-version as generated from the C# record (contracts/ui-metadata.json). */
const customerRestoreVersion: CommandMeta = {
  name: 'customer.restore-version',
  module: 'customer',
  label: { en: 'Restore customer version', et: 'Taasta kliendi versioon' },
  simulate: false,
  fields: [
    commandIdField,
    { name: 'customerId', type: 'reference', required: true, reference: { entity: 'customer' }, label: { en: 'Customer', et: 'Klient' } },
    { name: 'version', type: 'integer', required: true, label: { en: 'Version', et: 'Versioon' } },
    { name: 'expectedVersion', type: 'integer', required: false, label: { en: 'Expected version', et: 'Oodatav versioon' } },
  ],
};

const restore: RecordAction = {
  command: 'customer.restore-version',
  prefill: { customerId: '$self', version: '$historyVersion', expectedVersion: '$version' },
};

/** The customer record type as the server describes it after H17: it offers restore. */
const restorableCustomer: RecordMeta = { ...customerMeta, restore };

/** cust-1 at version 3: created, payment terms changed, VAT number cleared (H8). */
const threeVersions: RecordHistory = {
  record: 'sales.customer/cust-1',
  version: 3,
  changes: [
    ...customerHistory.changes,
    {
      fromVersion: 2,
      toVersion: 3,
      commandId: '55555555-5555-4555-8555-555555555555',
      command: 'customer.update',
      actor: { id: 'accountant@dev', kind: 'person' },
      onBehalfOf: null,
      reason: null,
      at: '2026-11-10T08:00:00Z',
      events: [],
      fields: [{ field: 'vatNumber', before: 'EE100000001', after: null }],
    },
  ],
};

function renderRecord(meta: RecordMeta, id: string, commands: CommandMeta[] = [...recordCommands, customerRestoreVersion]) {
  const client = fakeClient();
  client.getRecord.mockImplementation(async (entity, rid) => [customerRecord, invoiceRecord].find((r) => r.entity === entity && r.id === rid) ?? null);
  client.history.mockResolvedValue(threeVersions);
  const onAction = vi.fn();
  const utils = renderIn(
    <RecordView
      meta={meta}
      id={id}
      client={client}
      companyId="co-1"
      records={allRecords}
      queries={recordQueries}
      commands={commands}
      currency="EUR"
      commandLabel={commandLabel}
      onAction={onAction}
      onOpenRecord={vi.fn()}
      today="2026-11-10"
    />,
    'en',
  );
  return { client, onAction, ...utils };
}

const historyRows = () =>
  within(screen.getByRole('tabpanel', { name: 'History' }))
    .getAllByRole('row')
    .filter((r) => within(r).queryAllByRole('cell').length > 0);

describe('HistoryTable: versions (H16) and restore (H17)', () => {
  it('a "Version" column first, showing the version each change made', () => {
    renderIn(<HistoryTable history={threeVersions} meta={customerMeta} commandLabel={commandLabel} />, 'en');
    const headers = within(screen.getByRole('table')).getAllByRole('columnheader').map((h) => h.textContent?.trim());
    expect(headers[0]).toBe('Version');
    const rows = screen.getAllByRole('row').filter((r) => within(r).queryAllByRole('cell').length > 0);
    expect(rows.map((r) => within(r).getAllByRole('cell')[0]!.textContent?.trim())).toEqual(['1', '2', '3']);
  });

  it('Estonian: "Versioon"', () => {
    renderIn(<HistoryTable history={threeVersions} meta={customerMeta} commandLabel={commandLabel} />, 'et');
    expect(within(screen.getByRole('table')).getAllByRole('columnheader')[0]).toHaveTextContent('Versioon');
  });

  it('with onRestore, every row but the current version offers "Restore this version", which passes the row\'s version', async () => {
    const onRestore = vi.fn();
    const { user } = renderIn(<HistoryTable history={threeVersions} meta={customerMeta} commandLabel={commandLabel} onRestore={onRestore} />, 'en');
    const rows = screen.getAllByRole('row').filter((r) => within(r).queryAllByRole('cell').length > 0);
    expect(within(rows[0]!).getByRole('button', { name: 'Restore this version' })).toBeInTheDocument();
    expect(within(rows[1]!).getByRole('button', { name: 'Restore this version' })).toBeInTheDocument();
    expect(within(rows[2]!).queryByRole('button', { name: 'Restore this version' }), 'restoring the current version changes nothing').not.toBeInTheDocument();

    await user.click(within(rows[0]!).getByRole('button', { name: 'Restore this version' }));
    expect(onRestore).toHaveBeenCalledExactlyOnceWith(1);
  });

  it('without onRestore no row offers a restore', () => {
    renderIn(<HistoryTable history={threeVersions} meta={customerMeta} commandLabel={commandLabel} />, 'en');
    expect(screen.queryByRole('button', { name: 'Restore this version' })).not.toBeInTheDocument();
  });
});

describe('RecordView: Restore this version (H17)', () => {
  it('on the version 1 row it hands over customer.restore-version with the customer, version 1 and the current version', async () => {
    const { user, onAction } = renderRecord(restorableCustomer, 'cust-1');
    await user.click(await screen.findByRole('tab', { name: 'History' }));
    await waitFor(() => expect(historyRows()).toHaveLength(3));

    await user.click(within(historyRows()[0]!).getByRole('button', { name: 'Restore this version' }));

    expect(onAction).toHaveBeenCalledTimes(1);
    const [action, prefill] = onAction.mock.calls[0]!;
    expect(action.command).toBe('customer.restore-version');
    expect(prefill).toMatchObject({
      customerId: { id: 'cust-1', label: 'Põhja Puit OÜ' },
      version: 1,
      expectedVersion: customerRecord.version,
    });
    expect(typeof prefill.version, 'the contract field is an integer').toBe('number');
  });

  it('the version 2 row restores version 2, not the latest or the first', async () => {
    const { user, onAction } = renderRecord(restorableCustomer, 'cust-1');
    await user.click(await screen.findByRole('tab', { name: 'History' }));
    await waitFor(() => expect(historyRows()).toHaveLength(3));
    await user.click(within(historyRows()[1]!).getByRole('button', { name: 'Restore this version' }));
    expect(onAction.mock.calls[0]![1]).toMatchObject({ version: 2 });
  });

  it('a record type without a restore command (posted invoice) offers no restore', async () => {
    const { user } = renderRecord(invoiceMeta, 'SI-1');
    await user.click(await screen.findByRole('tab', { name: 'History' }));
    await waitFor(() => expect(historyRows().length).toBeGreaterThan(0));
    expect(screen.queryByRole('button', { name: 'Restore this version' })).not.toBeInTheDocument();
  });

  it('a restore whose command the caller does not have is not offered', async () => {
    const { user } = renderRecord(restorableCustomer, 'cust-1', recordCommands);
    await user.click(await screen.findByRole('tab', { name: 'History' }));
    await waitFor(() => expect(historyRows()).toHaveLength(3));
    expect(screen.queryByRole('button', { name: 'Restore this version' })).not.toBeInTheDocument();
  });
});

describe('lockedFieldsFor (H15, H17)', () => {
  it('the Edit action locks the record\'s own reference and nothing else', () => {
    const edit = customerMeta.actions!.find((a) => a.command === 'customer.update')!;
    expect(lockedFieldsFor(edit)).toEqual(['customerId']);
  });

  it('a restore locks the record and the version being restored', () => {
    expect([...lockedFieldsFor(restore)].sort()).toEqual(['customerId', 'version']);
  });

  it('Credit (as the server describes it) locks the invoice it credits; the posting date stays editable', () => {
    const credit: RecordAction = { command: 'sales.post-credit-memo', prefill: { invoiceNo: '$self', postingDate: '$today' } };
    expect(lockedFieldsFor(credit)).toEqual(['invoiceNo']);
  });
});

describe('RecordView: a related list loads further pages (H14)', () => {
  it('the customer\'s invoices: "Show more" reads the next page with the same filter and the cursor', async () => {
    const client = fakeClient();
    client.getRecord.mockResolvedValue(customerRecord);
    const page1 = Array.from({ length: 100 }, (_, i) => ({ ...invoiceRow, id: `SI-${200 - i}`, no: `SI-${200 - i}`, entries: undefined }));
    client.queryPage.mockImplementation(async (name, _c, filter, after) => {
      if (name !== 'sales.invoice-list' || filter?.['customerId'] !== 'cust-1') return { rows: [], nextAfter: null };
      return after === undefined ? { rows: page1, nextAfter: 'after-SI-101' } : { rows: [{ ...invoiceRow, id: 'SI-100', no: 'SI-100', entries: undefined }], nextAfter: null };
    });
    const { user } = renderIn(
      <RecordView
        meta={customerMeta}
        id="cust-1"
        client={client}
        companyId="co-1"
        records={allRecords}
        queries={recordQueries}
        commands={recordCommands}
        currency="EUR"
        commandLabel={commandLabel}
        onAction={vi.fn()}
        onOpenRecord={vi.fn()}
        today="2026-11-10"
      />,
      'en',
    );
    await screen.findByRole('gridcell', { name: 'SI-200' });
    expect(screen.queryByRole('gridcell', { name: 'SI-100' })).not.toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Show more' }));

    expect(await screen.findByRole('gridcell', { name: 'SI-100' })).toBeInTheDocument();
    const next = client.queryPage.mock.calls.find((c) => c[3] !== undefined)!;
    expect(next[0]).toBe('sales.invoice-list');
    expect(next[2]).toEqual({ customerId: 'cust-1' });
    expect(next[3]).toBe('after-SI-101');
    expect(screen.queryByRole('button', { name: 'Show more' })).not.toBeInTheDocument();
  });
});
