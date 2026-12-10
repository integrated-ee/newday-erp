import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen } from '@testing-library/react';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { RecordData, RecordMeta } from '../contracts/types';
import { fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { RecordView } from './RecordView';

// Party snapshot (docs/specs/party-snapshot.md, issue #247) S10 and S18 on the REAL generated metadata: a
// posted document shows the customer's or vendor's registration number, VAT number, address and record
// version as it was posted; a document posted before snapshots has none of them, and its record screen
// shows "—" for each, never an empty value or the party's current data.

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));
const records = catalog.records ?? [];

function meta(entity: string): RecordMeta {
  const m = records.find((r) => r.entity === entity);
  if (!m) throw new Error(`the real metadata has no record ${entity}`);
  return m;
}

const documents = [
  { entity: 'sales-invoice', party: 'customer', label: 'Customer' },
  { entity: 'sales-credit-memo', party: 'customer', label: 'Customer' },
  { entity: 'purchase-invoice', party: 'vendor', label: 'Vendor' },
  { entity: 'purchase-credit-memo', party: 'vendor', label: 'Vendor' },
] as const;

function record(entity: string, party: string, snapshot: Record<string, unknown>): RecordData {
  return {
    id: 'DOC-1',
    entity,
    stream: `${entity}/DOC-1`,
    version: 1,
    values: {
      number: 'DOC-1',
      [party]: { id: 'party-1', label: 'Acme OÜ' },
      currency: 'EUR',
      lines: [],
      ...snapshot,
    },
  };
}

async function show(entity: string, data: RecordData) {
  const client = fakeClient();
  client.getRecord.mockImplementation(async () => data);
  renderIn(
    <RecordView
      meta={meta(entity)}
      id="DOC-1"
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
  await screen.findByRole('heading', { level: 1, name: 'DOC-1' });
}

/** The <dd> after the <dt> with this text, wherever the record shows the field. */
function definition(term: string): string | undefined {
  const dt = screen.getAllByRole('term').find((t) => t.textContent?.trim() === term);
  expect(dt, `the record must show "${term}"`).toBeDefined();
  return dt!.nextElementSibling?.textContent?.trim();
}

describe('record screen: the party as the document names it', () => {
  it.each(documents)('$entity of an old document shows "—" for each snapshot field', async ({ entity, party, label }) => {
    await show(entity, record(entity, party, { [`${party}RegistrationNumber`]: null, [`${party}VatNumber`]: null, [`${party}Address`]: null, [`${party}Version`]: null }));

    for (const field of ['registration number', 'VAT number', 'address', 'record version']) {
      expect(definition(`${label} ${field}`), `${label} ${field} without a value must read "—"`).toBe('—');
    }
  });

  it.each(documents)('$entity shows the snapshot values', async ({ entity, party, label }) => {
    await show(
      entity,
      record(entity, party, {
        [`${party}RegistrationNumber`]: '10000001',
        [`${party}VatNumber`]: 'EE100000001',
        [`${party}Address`]: 'Tartu mnt 1, Tallinn',
        [`${party}Version`]: 1,
      }),
    );

    expect(definition(`${label} registration number`)).toBe('10000001');
    expect(definition(`${label} VAT number`)).toBe('EE100000001');
    expect(definition(`${label} address`)).toBe('Tartu mnt 1, Tallinn');
    expect(definition(`${label} record version`)).toBe('1');
  });
});
