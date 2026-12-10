import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen, waitFor, within } from '@testing-library/react';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { CommandMeta, Locale, RecordData, RecordMeta } from '../contracts/types';
import { trimDecimal } from '../format/decimal';
import { fakeClient } from '../test/fixtures';
import { parentRecord, rentRecord } from '../test/recurringJournalFixtures';
import { renderIn } from '../test/render';
import { RecordView } from './RecordView';

// Spec docs/specs/recurring-journal-ui.md RJ28, RJ29 (the template record) and RJ66 (a posted journal links to its
// template) (#366), on the REAL generated metadata: contracts/ui-metadata.json carries the recurring-journal record, its
// lines, its Posted journals list and its Post now and Edit actions once the ledger reads exist. The values are what
// GET /records/recurring-journal/RENT and GET /queries/journal.list?recurringCode=RENT return per RJ20 and RJ26.

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));

function record(entity: string): RecordMeta {
  const r = (catalog.records ?? []).find((x) => x.entity === entity);
  if (!r) throw new Error(`the real metadata has no record ${entity} (spec recurring-journal-ui); it has ${(catalog.records ?? []).map((x) => x.entity).join(', ')}`);
  return r;
}

const journalRow = (n: number, postingDate: string, status: 'posted' | 'reversed', reversedOn: string | null) => ({
  id: `GJ-${n}`,
  number: `GJ-${n}`,
  postingDate,
  description: 'Office rent',
  total: '500.00',
  status,
  reverseOn: null,
  reversedOn,
  recurringCode: 'RENT',
});

/** RJ26: RENT's journals, newest first. */
const POSTINGS = [journalRow(3, '2026-11-30', 'posted', null), journalRow(1, '2026-10-31', 'reversed', '2026-10-31')];

function renderRecord(meta: RecordMeta, data: RecordData, options: { locale?: Locale; commands?: CommandMeta[] } = {}) {
  const client = fakeClient();
  client.getRecord.mockResolvedValue(data);
  client.queryPage.mockImplementation(async (name, _company, filter) => ({
    rows: name === 'journal.list' && filter?.['recurringCode'] === 'RENT' ? POSTINGS : [],
    nextAfter: null,
  }));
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
      commands={options.commands ?? catalog.commands}
      currency="EUR"
      commandLabel={(c) => c}
      onAction={onAction}
      onOpenRecord={onOpenRecord}
      today="2026-11-30"
    />,
    options.locale ?? 'en',
  );
  return { client, onAction, onOpenRecord, ...utils };
}

const headersOf = (table: HTMLElement) => within(table).getAllByRole('columnheader').map((h) => h.textContent?.trim() ?? '');

describe('RJ28: the recurring journal record', () => {
  it('shows RENT, its total and its lines with account (a link), account name, debit and credit; no Amount column', async () => {
    // [SCENARIO] RJ28 with RJ20's values.
    const { onOpenRecord, user } = renderRecord(record('recurring-journal'), rentRecord());

    await screen.findByRole('heading', { level: 1, name: /RENT/ });
    expect(screen.getAllByText('Office rent').length).toBeGreaterThan(0);
    const link = await screen.findByRole('link', { name: '4100' });
    const row = link.closest('tr')!;
    expect(within(row).getByText('Muud tegevuskulud')).toBeInTheDocument();
    expect(within(row).getByText('500.00')).toBeInTheDocument();
    const headers = headersOf(row.closest('table')!);
    for (const header of ['Account', 'Account name', 'Description', 'Debit', 'Credit', 'Dimensions']) {
      expect(headers.some((h) => h.startsWith(header)), `${header} in ${headers.join(' | ')}`).toBe(true);
    }
    expect(headers.some((h) => h.startsWith('Amount')), 'the signed amount is hidden: Debit and Credit show it').toBe(false);

    await user.click(link);
    expect(onOpenRecord).toHaveBeenCalledWith('account', '4100');
  });

  it('a line with a dimension shows it as DEPT=SALES (not a list)', async () => {
    // [SCENARIO] RJ21 on the screen.
    renderRecord(record('recurring-journal'), parentRecord());

    await screen.findByRole('heading', { level: 1, name: /PARENT/ });
    const row = (await screen.findByText('Management fee')).closest('tr')!;
    expect(within(row).getByText('DEPT=SALES')).toBeInTheDocument();
    expect(row.textContent).not.toContain('[object');
  });

  it('lists its posted journals, asked as journal.list with recurringCode RENT, each a link to its journal', async () => {
    // [SCENARIO] RJ28, RJ26
    const { client } = renderRecord(record('recurring-journal'), rentRecord());

    expect(await screen.findByRole('heading', { name: 'Posted journals' })).toBeInTheDocument();
    const gj3 = await screen.findByRole('link', { name: 'GJ-3' });
    expect(gj3.getAttribute('href')).toBe('/records/general-journal/GJ-3');
    expect(screen.getByRole('link', { name: 'GJ-1' })).toBeInTheDocument();
    expect(screen.getAllByText('Reversed').length).toBeGreaterThan(0);
    await waitFor(() =>
      expect(client.queryPage.mock.calls.some(([name, , filter]) => name === 'journal.list' && filter?.['recurringCode'] === 'RENT')).toBe(true),
    );
  });

  it('offers Post now, which prefills the code and today, and Edit, which prefills the template as it is', async () => {
    // [SCENARIO] RJ28, RJ48, RJ60
    const { onAction, user } = renderRecord(record('recurring-journal'), rentRecord(3));
    await screen.findByRole('heading', { level: 1, name: /RENT/ });

    await user.click(screen.getByRole('button', { name: 'Post now' }));
    expect(onAction).toHaveBeenCalledTimes(1);
    const [post, postPrefill] = onAction.mock.calls[0]!;
    expect(post).toMatchObject({ command: 'journal.post-recurring' });
    expect(postPrefill).toMatchObject({ postingDate: '2026-11-30' });
    const code = (postPrefill as Record<string, unknown>)['code'];
    expect(typeof code === 'string' ? code : (code as { id: string }).id).toBe('RENT');
    expect(Object.keys(postPrefill as object).sort()).toEqual(['code', 'postingDate']);

    await user.click(screen.getByRole('button', { name: 'Edit' }));
    const [edit, editPrefill] = onAction.mock.calls[1]!;
    expect(edit).toMatchObject({ command: 'journal.update-recurring' });
    expect(editPrefill).toMatchObject({ description: 'Office rent', reverseNextDay: false, expectedVersion: 3 });
    const lines = (editPrefill as Record<string, unknown>)['lines'] as Record<string, unknown>[];
    const idOf = (v: unknown) => (typeof v === 'string' ? v : (v as { id: string }).id);
    expect(lines.map((l) => [idOf(l['account']), trimDecimal(String(l['amount']))])).toEqual([
      ['4100', '500'],
      ['1020', '-500'],
    ]);
  });

  it('Estonian: Kirjenda kohe, Muuda, Kirjendatud kanded, Deebet, Kreedit, Konto nimi', async () => {
    // [SCENARIO] RJ73
    renderRecord(record('recurring-journal'), rentRecord(), { locale: 'et' });
    await screen.findByRole('heading', { level: 1, name: /RENT/ });

    expect(screen.getByRole('button', { name: 'Kirjenda kohe' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Muuda' })).toBeInTheDocument();
    expect(await screen.findByRole('heading', { name: 'Kirjendatud kanded' })).toBeInTheDocument();
    const table = (await screen.findByRole('link', { name: '4100' })).closest('table')!;
    for (const header of ['Konto nimi', 'Deebet', 'Kreedit']) {
      expect(headersOf(table).some((h) => h.startsWith(header)), `${header} in ${headersOf(table).join(' | ')}`).toBe(true);
    }
  });
});

describe('RJ29: what the person may not run is not offered', () => {
  it('without journal.post-recurring and journal.update-recurring there is no Post now and no Edit; the lines still show', async () => {
    // [SCENARIO] RJ29 (ui-permissions U70): the page passes only the permitted commands.
    const commands = catalog.commands.filter((c) => c.name !== 'journal.post-recurring' && c.name !== 'journal.update-recurring');
    renderRecord(record('recurring-journal'), rentRecord(), { commands });

    await screen.findByRole('heading', { level: 1, name: /RENT/ });
    expect(await screen.findByRole('link', { name: '4100' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Post now' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Edit' })).not.toBeInTheDocument();
  });
});

describe('RJ66: a journal posted from a template links to it', () => {
  it('GJ-3 shows Recurring journal RENT as a link that opens the template in the app', async () => {
    // [SCENARIO] RJ61, RJ66
    const gj3: RecordData = {
      id: 'GJ-3',
      entity: 'general-journal',
      stream: 'ledger.journal/00000000-0000-0000-0000-0000000000c1:GJ-3',
      version: 1,
      values: {
        number: 'GJ-3',
        status: 'posted',
        postingDate: '2026-11-30',
        description: 'Office rent',
        reverseOn: null,
        reversedOn: null,
        recurringCode: 'RENT',
        total: '500.00',
        lines: [
          { lineNo: 1, account: '4100', accountName: 'Muud tegevuskulud', description: 'Office rent', debit: '500.00', credit: '0.00', dimensions: null },
          { lineNo: 2, account: '1020', accountName: 'Arvelduskontod', description: 'Office rent', debit: '0.00', credit: '500.00', dimensions: null },
        ],
      },
    };
    const { onOpenRecord, user } = renderRecord(record('general-journal'), gj3);
    await screen.findByRole('heading', { level: 1, name: /GJ-3/ });

    const link = await screen.findByRole('link', { name: 'RENT' });
    expect(link.getAttribute('href')).toBe('/records/recurring-journal/RENT');
    await user.click(link);
    expect(onOpenRecord).toHaveBeenCalledWith('recurring-journal', 'RENT');
    expect(onOpenRecord).toHaveBeenCalledTimes(1);
  });
});
