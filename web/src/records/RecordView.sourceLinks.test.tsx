import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen, waitFor } from '@testing-library/react';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { CommandMeta, RecordAction, RecordData, RecordMeta } from '../contracts/types';
import { fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { buildPayload } from '../views/formValues';
import { prefillFor } from './recordModel';
import { RecordView } from './RecordView';

// Review of #363 (ADR 0025): an account's journal line whose source has no record (RV-1) is plain text and a click on
// it still explains the line, while a click on a source link opens the record only; and a record's own reference
// prefilled into a text field keeps its label on screen and is sent as its id.

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));

function record(entity: string): RecordMeta {
  const r = (catalog.records ?? []).find((x) => x.entity === entity);
  if (!r) throw new Error(`the real metadata has no record ${entity}`);
  return r;
}

const account1200: RecordData = {
  id: '1200',
  entity: 'account',
  stream: 'finance.account/00000000-0000-0000-0000-0000000000c1:1200',
  version: 1,
  values: { no: '1200', name: 'Nõuded ostjate vastu', category: 'asset', directPosting: false, blocked: false, balance: '127.72' },
};

const rows = [
  { id: '8:0', account: '1200', postingDate: '2026-11-30', documentNo: 'RV-1', description: 'Revaluation', debit: '3.72', credit: '0.00', sourceEntity: null, sourceId: null },
  { id: '2:0', account: '1200', postingDate: '2026-11-05', documentNo: 'SI-1', description: 'Invoice', debit: '124.00', credit: '0.00', sourceEntity: 'sales-invoice', sourceId: 'SI-1' },
];

function renderAccount() {
  const client = fakeClient();
  client.getRecord.mockResolvedValue(account1200);
  client.queryPage.mockImplementation(async (name) => ({ rows: name === 'account.journal-line-list' ? rows : [], nextAfter: null }));
  const onOpenRecord = vi.fn();
  const utils = renderIn(
    <RecordView
      meta={record('account')}
      id="1200"
      client={client}
      companyId="co-1"
      records={catalog.records ?? []}
      queries={catalog.queries}
      commands={catalog.commands}
      currency="EUR"
      commandLabel={(c) => c}
      onAction={vi.fn()}
      onOpenRecord={onOpenRecord}
      today="2026-11-30"
    />,
  );
  return { client, onOpenRecord, ...utils };
}

describe("an account's journal lines: links and the row's explain", () => {
  it('a document number without a record is plain text, and clicking it explains the line', async () => {
    const { client, onOpenRecord, user } = renderAccount();

    const plain = await screen.findByText('RV-1');
    expect(plain.closest('a')).toBeNull();
    await user.click(plain);

    await waitFor(() => expect(client.explain).toHaveBeenCalledWith(expect.objectContaining({ kind: 'line', sequence: '8', line: 0 }), 'co-1'));
    expect(onOpenRecord).not.toHaveBeenCalled();
  });

  it('a source link opens its record and does not also explain the line', async () => {
    const { client, onOpenRecord, user } = renderAccount();

    await user.click(await screen.findByRole('link', { name: 'SI-1' }));

    expect(onOpenRecord).toHaveBeenCalledWith('sales-invoice', 'SI-1');
    expect(onOpenRecord).toHaveBeenCalledTimes(1);
    expect(client.explain.mock.calls.filter(([target]) => (target as { kind: string }).kind === 'line')).toEqual([]);
  });
});

describe('$self into a text field', () => {
  const inboxItem: RecordMeta = {
    entity: 'inbox-item',
    label: { en: 'Inbox item', et: 'Postkasti kirje' },
    stream: 'inbox.item',
    titleField: 'subject',
    fields: [{ name: 'subject', type: 'text', required: true, label: { en: 'Subject', et: 'Teema' } }],
  };
  const item: RecordData = {
    id: '6f1c2a40-0000-4000-8000-000000000001',
    entity: 'inbox-item',
    stream: 'inbox.item/6f1c2a40-0000-4000-8000-000000000001',
    version: 1,
    values: { subject: 'Invoice from Põhja Puit' },
  };
  const command = (name: string): CommandMeta => {
    const c = catalog.commands.find((x) => x.name === name);
    if (!c) throw new Error(`the real metadata has no command ${name}`);
    return c;
  };
  // The real inbox.complete: itemId is a uuid member, a text field in the form (no reference).
  const complete = command('inbox.complete');
  const action: RecordAction = { command: 'inbox.complete', prefill: { itemId: '$self' } };

  it('keeps the record\'s title for the locked field and sends the id', () => {
    const prefill = prefillFor(action, complete, inboxItem, item, '2026-11-30');

    expect(prefill['itemId']).toEqual({ id: item.id, label: 'Invoice from Põhja Puit' });
    expect(buildPayload(complete, prefill, {})['itemId']).toBe(item.id);
  });

  it('a number that is the id itself is prefilled as text (journal.reverse GJ-1)', () => {
    const gj1: RecordData = { ...item, id: 'GJ-1', entity: 'general-journal', stream: 'ledger.journal/x:GJ-1', values: { number: 'GJ-1' } };
    const reverse = record('general-journal').actions!.find((a) => a.command === 'journal.reverse')!;

    expect(prefillFor(reverse, command('journal.reverse'), record('general-journal'), gj1, '2026-11-30')).toEqual({ journalNo: 'GJ-1', postingDate: '2026-11-30' });
  });

  it('only a record reference is sent as its id: a labels map with an "id" (Indonesian) label is sent as it is', () => {
    // The real form leaves schema.add-field's labels map out; were it a text field holding an object, it must go out whole.
    const real = command('schema.add-field');
    const add: CommandMeta = { ...real, fields: [...real.fields, { name: 'labels', type: 'text', required: true, label: { en: 'Labels', et: 'Sildid' } }] };
    const labels = { en: 'Size', id: 'Ukuran' };

    expect(complete.fields.find((f) => f.name === 'itemId')?.type).toBe('text');
    expect(buildPayload(add, { entity: 'customer', name: 'size', labels, type: 'text' }, {})['labels']).toEqual(labels);
    expect(buildPayload(add, { entity: 'customer', name: 'size', labels: { id: 'Ukuran', label: 'x', en: 'Size' } }, {})['labels']).toEqual({ id: 'Ukuran', label: 'x', en: 'Size' });
  });
});
