import { screen, within } from '@testing-library/react';
import type { Explanation, ExplainedLine, ExplainTarget, RecordData } from '../contracts/types';
import { adaptExplanation, adaptResult, parseJsonExact } from '../api/adapt';
import { fakeClient } from '../test/fixtures';
import {
  allRecords,
  commandLabel,
  documentTarget,
  invoiceEntry,
  invoiceMeta,
  invoiceRecord,
  receivableLine,
  recordCommands,
  recordQueries,
  revenueLine,
  vatLine,
} from '../test/recordFixtures';
import { renderIn } from '../test/render';
import { JournalLinesTable } from '../widgets';
import { ExplainPanel } from './ExplainPanel';
import { RecordView } from './RecordView';

// docs/specs/chart-of-accounts.md A12-A16: every journal line the app shows names its account, "1200 Nõuded ostjate
// vastu", in the simulation preview, the posted document's journal and the explain panel. The name comes from the
// server (the account as it was when the entry was posted); the browser never looks one up. A line without a name
// (no account record) shows the number alone.

const named = (line: ExplainedLine, accountName: string | null): ExplainedLine => ({ ...line, accountName });

const namedEntry = {
  ...invoiceEntry,
  lines: [named(receivableLine, 'Nõuded ostjate vastu'), named(revenueLine, 'Müügitulu'), named(vatLine, 'Käibemaks')],
};

const namedDocument: Explanation = { target: documentTarget, amount: '0.00', currency: 'EUR', entryCount: 1, truncated: false, entries: [namedEntry] };

/** The text of the first cell of the row whose cells include `amount`. */
function accountCell(table: HTMLElement, account: string): string {
  const row = within(table)
    .getAllByRole('row')
    .find((r) => (within(r).queryAllByRole('cell')[0]?.textContent ?? '').trim().startsWith(account));
  if (!row) throw new Error(`no row for account ${account}`);
  return (within(row).getAllByRole('cell')[0]!.textContent ?? '').replace(/\s+/g, ' ').trim();
}

describe('the wire: accountName on command results and explanations (A12, A13)', () => {
  it('a simulated result keeps each line\'s account name', () => {
    const body = parseJsonExact(`{
      "planId": "11111111-1111-4111-8111-111111111111", "mode": "simulate", "committed": false, "duplicate": false, "succeeded": true,
      "steps": [{ "command": "sales.post-invoice", "commandId": "11111111-1111-4111-8111-111111111111", "succeeded": true, "events": [], "numbers": [], "errors": [], "records": [],
        "journalEntries": [{ "postingDate": "2026-11-05", "documentNo": "SI-1", "description": null, "currency": "EUR", "lines": [
          { "account": "1200", "accountName": "Nõuded ostjate vastu", "amount": 434.00, "dimensions": {}, "description": "SI-1 Põhja Puit OÜ" },
          { "account": "3000", "accountName": "Müügitulu", "amount": -350.00, "dimensions": {}, "description": "SI-1 Teenused" },
          { "account": "9999", "accountName": null, "amount": -84.00, "dimensions": {}, "description": null } ] }] }],
      "errors": [] }`);

    const result = adaptResult(body, 'simulated', 'cmd-1');

    expect(result.journalLines.map((l) => [l.account, l.accountName])).toEqual([
      ['1200', 'Nõuded ostjate vastu'],
      ['3000', 'Müügitulu'],
      ['9999', undefined],
    ]);
  });

  it('an explanation keeps each line\'s account name, and null stays null', () => {
    const explanation = adaptExplanation(
      parseJsonExact(`{ "target": { "kind": "document", "documentNo": "SI-1" }, "amount": 0.00, "currency": "EUR", "entryCount": 1, "truncated": false,
        "entries": [{ "sequence": 17, "postingDate": "2026-11-05", "documentNo": "SI-1", "description": null, "amount": 0.00,
          "command": { "commandId": "11111111-1111-4111-8111-111111111111", "commandName": "sales.post-invoice", "planId": "11111111-1111-4111-8111-111111111111",
            "actor": { "id": "admin@dev", "kind": "person" }, "onBehalfOf": null, "committedAt": "2026-11-05T09:00:00Z", "reason": null,
            "sources": [], "policyDecisions": [], "reads": [], "events": [] },
          "lines": [
            { "index": 0, "account": "1200", "accountName": "Nõuded ostjate vastu", "amount": 434.00, "currency": "EUR", "description": null, "party": null,
              "taxDate": null, "sourceAmount": null, "sourceCurrency": null, "dimensions": {}, "facts": [] },
            { "index": 1, "account": "9999", "accountName": null, "amount": -434.00, "currency": "EUR", "description": null, "party": null,
              "taxDate": null, "sourceAmount": null, "sourceCurrency": null, "dimensions": {}, "facts": [] } ] }] }`),
    );

    const lines = explanation.entries[0]!.lines;
    expect(lines[0]!.accountName).toBe('Nõuded ostjate vastu');
    expect(lines[1]!.accountName ?? null).toBeNull();
  });
});

describe('JournalLinesTable: the simulation preview (A12, A16)', () => {
  it('shows "1200 Nõuded ostjate vastu", and the number alone for a line without a name', () => {
    renderIn(
      <JournalLinesTable
        caption="Journal lines"
        lines={[
          { account: '1200', accountName: 'Nõuded ostjate vastu', description: 'SI-1 Põhja Puit OÜ', debit: '434.00', credit: '0.00', currency: 'EUR' },
          { account: '3000', accountName: 'Müügitulu', description: 'SI-1 Teenused', debit: '0.00', credit: '350.00', currency: 'EUR' },
          { account: '2410', description: 'SI-1 Standardmäär 24%', debit: '0.00', credit: '84.00', currency: 'EUR' },
        ]}
      />,
      'et',
    );
    const table = screen.getByRole('table', { name: 'Journal lines' });

    expect(accountCell(table, '1200')).toBe('1200 Nõuded ostjate vastu');
    expect(accountCell(table, '3000')).toBe('3000 Müügitulu');
    expect(accountCell(table, '2410')).toBe('2410');
  });
});

describe('a posted document\'s journal and the explain panel name the accounts (A13, A14)', () => {
  const sameTarget = (a: ExplainTarget, b: ExplainTarget) => JSON.stringify(a) === JSON.stringify(b);

  it('the record\'s journal section shows the names the server sent', async () => {
    const client = fakeClient();
    client.getRecord.mockImplementation(async (entity, id) => ([invoiceRecord] as RecordData[]).find((r) => r.entity === entity && r.id === id) ?? null);
    client.query.mockImplementation(async () => []);
    client.explain.mockImplementation(async (target) => (sameTarget(target, documentTarget) ? namedDocument : null));
    renderIn(
      <RecordView
        meta={invoiceMeta}
        id="SI-1"
        companyId="co-1"
        records={allRecords}
        queries={recordQueries}
        commands={recordCommands}
        currency="EUR"
        commandLabel={commandLabel}
        onAction={vi.fn()}
        onOpenRecord={vi.fn()}
        today="2026-11-05"
        client={client}
      />,
      'en',
    );

    await screen.findByRole('heading', { name: 'Journal entries' });
    const table = (await screen.findAllByRole('table')).find((t) => within(t).queryByText(/SI-1 · /))!;

    expect(accountCell(table, '1200')).toBe('1200 Nõuded ostjate vastu');
    expect(accountCell(table, '3000')).toBe('3000 Müügitulu');
    expect(accountCell(table, '2410')).toBe('2410 Käibemaks');
  });

  it('the explain panel shows the names, and the number alone without one', async () => {
    const client = fakeClient();
    const unnamed: Explanation = { ...namedDocument, entries: [{ ...namedEntry, lines: [named(receivableLine, 'Nõuded ostjate vastu'), named(revenueLine, null)] }] };
    client.explain.mockImplementation(async () => unnamed);
    renderIn(
      <ExplainPanel
        target={documentTarget}
        title="SI-1"
        companyId="co-1"
        client={client}
        records={allRecords}
        commandLabel={commandLabel}
        onOpenRecord={vi.fn()}
        onClose={vi.fn()}
      />,
      'en',
    );

    const panel = await screen.findByRole('dialog', { name: 'Explain' });
    const table = await within(panel).findByRole('table', { name: 'Lines' });

    expect(accountCell(table, '1200')).toBe('1200 Nõuded ostjate vastu');
    expect(accountCell(table, '3000')).toBe('3000');
  });
});
