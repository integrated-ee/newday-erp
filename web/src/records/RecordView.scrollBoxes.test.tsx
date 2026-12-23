import { screen } from '@testing-library/react';
import type { DocumentsClient } from '../api/documents';
import type { Locale, QueryMeta, RecordMeta } from '../contracts/types';
import { fakeClient } from '../test/fixtures';
import { allRecords, commandLabel, customerMeta, customerRecord, invoiceList, invoiceMeta, invoiceRecord, invoiceRow, recordCommands } from '../test/recordFixtures';
import { renderIn } from '../test/render';
import { givenScrolling, givenSizes, stopScrolling } from '../test/scrolling';
import { QueryPreviewPanel } from '../views/QueryPreviewPanel';
import { RecordView } from './RecordView';

// #955: the scrolling box around a record's lines, a related list or its emails says which record it belongs to, so a screen
// reader does not meet two regions of one name: the section is still found by its label alone (planning MRP83).

beforeEach(() => {
  givenSizes({ content: 900, box: 300 });
  givenScrolling();
});

afterEach(() => {
  vi.restoreAllMocks();
  stopScrolling();
});

/** A list whose rows open nothing and whose amounts are not explained, so its box has no control inside. */
const plainList: QueryMeta = {
  ...invoiceList,
  entity: 'posting',
  columns: invoiceList.columns.map(({ hints: _hints, ...column }) => column).filter((c) => c.type !== 'id'),
};

const emails = [{ id: 'm-1', to: 'arved@acme.ee', status: 'sent', detail: null, updatedAt: '2026-11-20T10:02:00Z' }];

function renderRecord(meta: RecordMeta, id: string, locale: Locale = 'en') {
  const client = fakeClient();
  client.getRecord.mockImplementation(async (entity, wanted) => [customerRecord, invoiceRecord].find((r) => r.entity === entity && r.id === wanted) ?? null);
  client.query.mockImplementation(async (name) => (name === 'sales.invoice-list' ? [invoiceRow] : name === 'email.list' ? emails : []));
  const documents = { getDocumentStatus: vi.fn(async () => null), downloadAttachment: vi.fn(async () => new Blob()) } satisfies DocumentsClient;
  return renderIn(
    <RecordView meta={meta} id={id} client={client} documents={documents} companyId="co-1" records={allRecords} queries={[plainList]} commands={recordCommands} currency="EUR" commandLabel={commandLabel} onAction={vi.fn()} onOpenRecord={vi.fn()} today="2026-11-30" />,
    locale,
  );
}

const names = () => screen.getAllByRole('region').map((r) => r.getAttribute('aria-label') ?? document.getElementById(r.getAttribute('aria-labelledby') ?? '')?.textContent);

const customer = String(customerRecord.values.name);

it.each<[string, RecordMeta, string, Locale, string, string]>([
  ['the lines', invoiceMeta, invoiceRecord.id, 'en', 'Lines', 'SI-1 · Lines'],
  ['the lines', invoiceMeta, invoiceRecord.id, 'et', 'Read', 'SI-1 · Read'],
  ['a related list', customerMeta, customerRecord.id, 'en', 'Sales invoices', `${customer} · Sales invoices`],
  ['a related list', customerMeta, customerRecord.id, 'et', 'Müügiarved', `${customer} · Müügiarved`],
  ['the emails', { ...invoiceMeta, document: 'sales-invoice' }, invoiceRecord.id, 'en', 'Emails', 'SI-1 · Emails'],
  ['the emails', { ...invoiceMeta, document: 'sales-invoice' }, invoiceRecord.id, 'et', 'E-kirjad', 'SI-1 · E-kirjad'],
])('%s: the section by its label, the box by the record and the label', async (_what, meta, id, locale, section, box) => {
  renderRecord(meta, id, locale);

  const inner = await screen.findByRole('region', { name: box });
  expect(inner).toHaveAttribute('tabindex', '0');
  expect(screen.getByRole('region', { name: section })).toContainElement(inner);
  expect(new Set(names()).size).toBe(names().length);
});

it("a form's query preview: the section by its title, the box by the title and the query", async () => {
  const client = fakeClient();
  client.query.mockResolvedValue([invoiceRow]);
  renderIn(<QueryPreviewPanel preview={{ query: plainList.name, filters: {}, title: { en: 'Effect of the change', et: 'Muutuse mõju' } }} fields={[]} values={{}} client={client} companyId="co-1" query={plainList} delay={0} />);

  const inner = await screen.findByRole('region', { name: 'Effect of the change · Sales invoices' });
  expect(screen.getByRole('region', { name: 'Effect of the change' })).toContainElement(inner);
});
