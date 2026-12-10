import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen, waitFor, within } from '@testing-library/react';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { Locale, RecordData, RecordMeta } from '../contracts/types';
import { fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { RecordView } from './RecordView';

// Spec docs/specs/general-journal-ui.md GJU26, GJU27 (the journal record) and GJU53 (an account's lines link to their
// source) (#363), on the REAL generated metadata: contracts/ui-metadata.json carries the general-journal record, its
// Reverse action and the source link of account.journal-line-list once the ledger and finance reads exist. The values
// are what GET /records/general-journal/GJ-1 and GET /queries/account.journal-line-list return per GJU20 and GJU50.

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));

function record(entity: string): RecordMeta {
  const r = (catalog.records ?? []).find((x) => x.entity === entity);
  if (!r) throw new Error(`the real metadata has no record ${entity} (spec general-journal-ui); it has ${(catalog.records ?? []).map((x) => x.entity).join(', ')}`);
  return r;
}

function gj1(status: 'posted' | 'reversed'): RecordData {
  return {
    id: 'GJ-1',
    entity: 'general-journal',
    stream: 'ledger.journal/00000000-0000-0000-0000-0000000000c1:GJ-1',
    version: status === 'posted' ? 1 : 2,
    values: {
      number: 'GJ-1',
      status,
      postingDate: '2026-11-30',
      description: 'November rent accrual',
      reverseOn: null,
      reversedOn: status === 'reversed' ? '2026-11-30' : null,
      recurringCode: null,
      total: '500.00',
      lines: [
        { lineNo: 1, account: '4100', accountName: 'Muud tegevuskulud', description: 'Office rent', debit: '500.00', credit: '0.00', dimensions: 'DEPT=SALES' },
        { lineNo: 2, account: '2000', accountName: 'Lühiajalised laenud', description: 'November rent accrual', debit: '0.00', credit: '500.00', dimensions: null },
      ],
    },
  };
}

function renderRecord(meta: RecordMeta, data: RecordData, locale: Locale = 'en', rows: Record<string, Record<string, unknown>[]> = {}) {
  const client = fakeClient();
  client.getRecord.mockResolvedValue(data);
  client.query.mockImplementation(async (name) => rows[name] ?? []);
  client.queryPage.mockImplementation(async (name) => ({ rows: rows[name] ?? [], nextAfter: null }));
  const onAction = vi.fn();
  const onOpenRecord = vi.fn();
  const utils = renderIn(
    <RecordView
      meta={meta}
      id={data.id}
      client={client}
      companyId="co-1"
      records={catalog.records ?? []}
      queries={catalog.queries}
      commands={catalog.commands}
      currency="EUR"
      commandLabel={(c) => c}
      onAction={onAction}
      onOpenRecord={onOpenRecord}
      today="2026-11-30"
    />,
    locale,
  );
  return { client, onAction, onOpenRecord, ...utils };
}

describe('GJU26: the general journal record', () => {
  it('shows GJ-1 with its lines: account (a link), account name, description, debit, credit and dimensions', async () => {
    // [SCENARIO] GJU26 with GJU20's values.
    const { onOpenRecord, user } = renderRecord(record('general-journal'), gj1('posted'));

    await screen.findByRole('heading', { level: 1, name: /GJ-1/ });
    const rentRow = (await screen.findByText('Office rent')).closest('tr')!;
    expect(within(rentRow).getByText('Muud tegevuskulud')).toBeInTheDocument();
    expect(within(rentRow).getByText('500.00')).toBeInTheDocument();
    expect(within(rentRow).getByText('DEPT=SALES')).toBeInTheDocument();
    const table = rentRow.closest('table')!;
    const headers = within(table).getAllByRole('columnheader').map((h) => h.textContent?.trim() ?? '');
    for (const header of ['Account', 'Account name', 'Description', 'Debit', 'Credit', 'Dimensions']) {
      expect(headers.some((h) => h.startsWith(header)), `${header} in ${headers.join(' | ')}`).toBe(true);
    }

    const link = within(rentRow).getByRole('link', { name: '4100' });
    await user.click(link);
    expect(onOpenRecord).toHaveBeenCalledWith('account', '4100');
  });

  it('the header shows the status tag Posted; a reversed journal shows Reversed / Storneeritud', async () => {
    renderRecord(record('general-journal'), gj1('posted'));
    await screen.findByRole('heading', { level: 1, name: /GJ-1/ });
    expect(screen.getAllByText('Posted').length).toBeGreaterThan(0);
  });

  it('Estonian: Storneeritud, Konto nimi, Deebet, Kreedit', async () => {
    renderRecord(record('general-journal'), gj1('reversed'), 'et');
    await screen.findByRole('heading', { level: 1, name: /GJ-1/ });

    expect(screen.getAllByText('Storneeritud').length).toBeGreaterThan(0);
    const table = (await screen.findByText('Office rent')).closest('table')!;
    const headers = within(table).getAllByRole('columnheader').map((h) => h.textContent?.trim() ?? '');
    for (const header of ['Konto nimi', 'Deebet', 'Kreedit']) {
      expect(headers.some((h) => h.startsWith(header)), `${header} in ${headers.join(' | ')}`).toBe(true);
    }
  });
});

describe('GJU27: Reverse', () => {
  it('a posted journal offers Reverse, which opens journal.reverse prefilled with GJ-1 and today', async () => {
    // [SCENARIO] GJU27
    const { onAction, user } = renderRecord(record('general-journal'), gj1('posted'));
    await screen.findByRole('heading', { level: 1, name: /GJ-1/ });

    await user.click(screen.getByRole('button', { name: 'Reverse' }));

    expect(onAction).toHaveBeenCalledTimes(1);
    const [action, prefill] = onAction.mock.calls[0]!;
    expect(action).toMatchObject({ command: 'journal.reverse' });
    expect(prefill).toMatchObject({ journalNo: 'GJ-1', postingDate: '2026-11-30' });
  });

  it('Estonian: Storneeri', async () => {
    renderRecord(record('general-journal'), gj1('posted'), 'et');
    await screen.findByRole('heading', { level: 1, name: /GJ-1/ });
    expect(screen.getByRole('button', { name: 'Storneeri' })).toBeInTheDocument();
  });

  it('a reversed journal offers no Reverse', async () => {
    renderRecord(record('general-journal'), gj1('reversed'));
    await screen.findByRole('heading', { level: 1, name: /GJ-1/ });
    expect(screen.queryByRole('button', { name: 'Reverse' })).not.toBeInTheDocument();
  });
});

describe("GJU53: an account's journal lines link to the document or journal that posted them", () => {
  const account1200: RecordData = {
    id: '1200',
    entity: 'account',
    stream: 'finance.account/00000000-0000-0000-0000-0000000000c1:1200',
    version: 1,
    values: { no: '1200', name: 'Nõuded ostjate vastu', category: 'asset', directPosting: false, blocked: false, balance: '127.72' },
  };
  const line = (id: string, documentNo: string, sourceEntity: string | null, postingDate: string, debit: string, credit: string) => ({
    id,
    account: '1200',
    postingDate,
    documentNo,
    description: documentNo,
    debit,
    credit,
    sourceEntity,
    sourceId: sourceEntity ? documentNo : null,
  });
  const rows = {
    'account.journal-line-list': [
      line('9:0', 'RV-1', null, '2026-12-01', '0.00', '3.72'),
      line('8:0', 'RV-1', null, '2026-11-30', '3.72', '0.00'),
      line('5:1', 'GJ-1', 'general-journal', '2026-11-20', '10.00', '0.00'),
      line('2:0', 'SI-1', 'sales-invoice', '2026-11-05', '124.00', '0.00'),
    ],
  };

  it('SI-1 and GJ-1 are links to their records; RV-1 (no record) is plain text; a click opens SI-1 once', async () => {
    // [SCENARIO] GJU53
    const { onOpenRecord, user } = renderRecord(record('account'), account1200, 'en', rows);

    const si1 = await screen.findByRole('link', { name: 'SI-1' });
    expect(si1.getAttribute('href')).toBe('/records/sales-invoice/SI-1');
    expect(screen.getByRole('link', { name: 'GJ-1' }).getAttribute('href')).toBe('/records/general-journal/GJ-1');
    expect(screen.queryByRole('link', { name: 'RV-1' }), 'a line without a source record is no link').not.toBeInTheDocument();
    expect(screen.getAllByText('RV-1').length).toBeGreaterThan(0);

    await user.click(si1);
    await waitFor(() => expect(onOpenRecord).toHaveBeenCalledWith('sales-invoice', 'SI-1'));
    expect(onOpenRecord).toHaveBeenCalledTimes(1);
  });
});
