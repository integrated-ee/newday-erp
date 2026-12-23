import { screen } from '@testing-library/react';
import type { RecordMeta } from '../contracts/types';
import { fakeClient } from '../test/fixtures';
import { allRecords, commandLabel, customerMeta, customerRecord, invoiceMeta, invoiceRecord, invoiceRow, recordCommands, recordQueries } from '../test/recordFixtures';
import { renderIn } from '../test/render';
import { givenScrolling, givenSizes, stopScrolling } from '../test/scrolling';
import { RecordView } from './RecordView';

// #955: the scrolling box around a record's lines, and around a related list, says which record it belongs to, so a screen
// reader does not meet two regions of one name: the section is still found by its label alone (planning MRP83).

beforeEach(() => {
  givenSizes({ content: 900, box: 300 });
  givenScrolling();
});

afterEach(() => {
  vi.restoreAllMocks();
  stopScrolling();
});

function renderRecord(meta: RecordMeta, id: string) {
  const client = fakeClient();
  client.getRecord.mockImplementation(async (entity, wanted) => [customerRecord, invoiceRecord].find((r) => r.entity === entity && r.id === wanted) ?? null);
  client.query.mockImplementation(async (name) => (name === 'sales.invoice-list' ? [invoiceRow] : []));
  return renderIn(
    <RecordView meta={meta} id={id} client={client} companyId="co-1" records={allRecords} queries={recordQueries} commands={recordCommands} currency="EUR" commandLabel={commandLabel} onAction={vi.fn()} onOpenRecord={vi.fn()} today="2026-11-30" />,
  );
}

it('the lines: the section by its label, the box by the record and the label', async () => {
  renderRecord(invoiceMeta, invoiceRecord.id);

  const section = await screen.findByRole('region', { name: 'Lines' });
  const box = screen.getByRole('region', { name: /^.+ · Lines$/ });
  expect(section).toContainElement(box);
  expect(box).toHaveAttribute('tabindex', '0');
});

it('no two regions of a record have one name', async () => {
  const { unmount } = renderRecord(invoiceMeta, invoiceRecord.id);
  await screen.findByRole('region', { name: 'Lines' });
  const names = () => screen.getAllByRole('region').map((r) => r.getAttribute('aria-label') ?? document.getElementById(r.getAttribute('aria-labelledby') ?? '')?.textContent);
  expect(new Set(names()).size).toBe(names().length);
  unmount();

  renderRecord(customerMeta, customerRecord.id);
  await screen.findByRole('table');
  expect(new Set(names()).size).toBe(names().length);
});
