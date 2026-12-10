import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { AuthUser } from '../auth/auth';
import type { RecordData, RecordMeta } from '../contracts/types';
import { ViewPage } from '../shell/pages';
import type { Session } from '../shell/session';
import { fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import type { ViewDefinition } from '../views/viewDefinition';
import { RecordView } from './RecordView';

// docs/specs/issued-numbers-and-annex-warnings.md IN50, IN51 (#409, decision 12) on the REAL generated metadata
// (contracts/ui-metadata.json): the invoice list has a column "Issued no." / "Väljastatud nr" after "Number" (the shipped
// view's columns of IN18), and the invoice record shows "Issued no." with the issued number, or "—" when there is none.

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('../shell/session', () => ({ useSession: () => session.value }));

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));
const records = catalog.records ?? [];

function meta(entity: string): RecordMeta {
  const m = records.find((r) => r.entity === entity);
  if (!m) throw new Error(`the real metadata has no record ${entity}`);
  return m;
}

/** The shipped view of IN18. */
const INVOICE_LIST: ViewDefinition = {
  id: 'sales.invoice-list',
  version: 1,
  kind: 'grid',
  title: { en: 'Sales invoices', et: 'Müügiarved' },
  query: 'sales.invoice-list',
  columns: [
    { field: 'number' },
    { field: 'issuedNo' },
    { field: 'customerName' },
    { field: 'postingDate' },
    { field: 'dueDate' },
    { field: 'total' },
    { field: 'status' },
  ],
};

const row = (no: string, issuedNo: string | null) => ({
  id: no,
  number: no,
  customerId: 'cust-1',
  customerName: 'Acme OÜ',
  postingDate: '2026-11-05',
  dueDate: '2026-11-19',
  currency: 'EUR',
  total: '124.00',
  status: 'posted',
  issuedNo,
});

function showList(locale: 'en' | 'et') {
  const client = fakeClient();
  client.queryPage.mockImplementation(async (name) =>
    name === 'sales.invoice-list' ? { rows: [row('SI-2', null), row('SI-1', 'MA2600040')], nextAfter: null } : { rows: [], nextAfter: null },
  );
  auth.user = { id: 'u1', name: 'Dev', email: 'dev@dev', tenant: 'dev', scopes: [], accessToken: 'dev:dev@dev' };
  session.value = {
    client,
    catalog,
    views: [INVOICE_LIST],
    companies: [],
    company: { id: 'c1', name: 'Demo OÜ', baseCurrency: 'EUR' },
    switchCompany: () => {},
    commandLabel: (c: string) => c,
  };
  return renderIn(
    <MemoryRouter initialEntries={['/views/sales.invoice-list']}>
      <Routes>
        <Route path="/views/:id" element={<ViewPage />} />
      </Routes>
    </MemoryRouter>,
    locale,
  );
}

function cells(grid: HTMLElement, no: string): string[] {
  const link = within(grid).getByRole('link', { name: no });
  const tr = link.closest('[role="row"]') ?? link.closest('tr');
  expect(tr, `${no} is in a row`).not.toBeNull();
  return [...tr!.querySelectorAll('[role="gridcell"], [role="cell"], td, th')].map((c) => c.textContent?.trim() ?? '');
}

describe('IN50 the invoice list has an Issued no. column after Number', () => {
  it.each([
    ['en', 'Number', 'Issued no.'],
    ['et', 'Number', 'Väljastatud nr'],
  ] as const)('%s: the header follows Number, SI-1 shows MA2600040 and SI-2 is empty', async (locale, number, issued) => {
    showList(locale);

    await screen.findByRole('link', { name: 'SI-1' });
    const grid = screen.getByRole('grid');
    const headers = within(grid).getAllByRole('columnheader').map((h) => h.textContent?.trim() ?? '');
    const at = headers.findIndex((h) => h.startsWith(number));
    expect(at, `the headers ${JSON.stringify(headers)} must have ${number}`).toBeGreaterThanOrEqual(0);
    expect(headers[at + 1]).toMatch(new RegExp(`^${issued.replace('.', '\\.')}`));

    const si1 = cells(grid, 'SI-1');
    const si2 = cells(grid, 'SI-2');
    const numberAt = si1.indexOf('SI-1');
    expect(si1[numberAt + 1]).toBe('MA2600040');
    expect(si2[si2.indexOf('SI-2') + 1]).toBe('');
  });
});

function invoice(issuedNo: string | null): RecordData {
  return {
    id: 'SI-1',
    entity: 'sales-invoice',
    stream: 'sales-invoice/SI-1',
    version: 1,
    values: { number: 'SI-1', customer: { id: 'cust-1', label: 'Acme OÜ' }, currency: 'EUR', lines: [], issuedNo },
  };
}

async function showRecord(data: RecordData) {
  const client = fakeClient();
  client.getRecord.mockImplementation(async () => data);
  renderIn(
    <RecordView
      meta={meta('sales-invoice')}
      id="SI-1"
      client={client}
      companyId="co-1"
      records={records}
      queries={catalog.queries}
      commands={catalog.commands}
      currency="EUR"
      commandLabel={(c) => c}
      onAction={vi.fn()}
      onOpenRecord={vi.fn()}
      today="2026-11-10"
    />,
  );
  await screen.findByRole('heading', { level: 1, name: 'SI-1' });
}

function definition(term: string): string | undefined {
  const dt = screen.getAllByRole('term').find((t) => t.textContent?.trim() === term);
  expect(dt, `the record must show "${term}"`).toBeDefined();
  return dt!.nextElementSibling?.textContent?.trim();
}

describe('IN51 the invoice record shows Issued no.', () => {
  it('SI-1 issued as MA2600040', async () => {
    await showRecord(invoice('MA2600040'));

    expect(definition('Issued no.')).toBe('MA2600040');
  });

  it('an invoice without one shows "—"', async () => {
    await showRecord(invoice(null));

    expect(definition('Issued no.')).toBe('—');
  });
});
