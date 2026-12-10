import { screen } from '@testing-library/react';
import type { FieldMeta, QueryMeta, RecordData, RecordMeta } from '../contracts/types';
import { fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { RecordView } from './RecordView';

// docs/specs/operations-web.md "OpenField" and "[Link] on the stock ledger" (OW19, OW77) in a record's related lists:
// a Used in row opens the BOM of its item (openField), a Stock ledger row opens the document its link names, and a
// standard revaluation (no record) is no link.

const text = (name: string, hints?: FieldMeta['hints']): FieldMeta => ({ name, type: 'text', required: false, label: { en: name, et: name }, ...(hints ? { hints } : {}) });
const record = (entity: string): RecordMeta => ({ entity, label: { en: entity, et: entity }, stream: entity, titleField: 'no', fields: [text('no')] });

const item: RecordMeta = {
  ...record('item'),
  related: [
    { id: 'used-in', label: { en: 'Used in', et: 'Kasutatakse' }, query: 'bom.where-used', filter: 'componentItemNo' },
    { id: 'ledger', label: { en: 'Stock ledger', et: 'Laoliikumised' }, query: 'stock.ledger', filter: 'itemNo' },
  ],
};

const queries: (QueryMeta & { openField: string })[] = [
  { name: 'bom.where-used', label: { en: 'Where used', et: 'Kasutuskohad' }, entity: 'bom', openField: 'itemNo', columns: [text('itemNo'), text('versionCode')] },
  {
    name: 'stock.ledger',
    label: { en: 'Stock ledger', et: 'Laoliikumised' },
    entity: 'stock-document',
    openField: 'documentNo',
    columns: [text('documentNo', { link: { entityField: 'documentEntity', idField: 'documentNo' } }), text('documentEntity', { hidden: true }), text('kind')],
  },
];

const widget: RecordData = { id: 'RESIN', entity: 'item', stream: 'item/RESIN', version: 1, values: { no: 'RESIN' } };

it('related rows open the record their openField or link names', async () => {
  const client = fakeClient();
  client.getRecord.mockResolvedValue(widget);
  client.queryPage.mockImplementation(async (name) => ({
    rows:
      name === 'bom.where-used'
        ? [{ id: 'RESIN|KIT|V1', itemNo: 'KIT', versionCode: 'V1' }]
        : [
            { id: 'l1', documentNo: 'SH-1', documentEntity: 'sales-shipment', kind: 'shipment' },
            { id: 'l2', documentNo: 'SV-1', documentEntity: '', kind: 'standard-revaluation' },
          ],
    nextAfter: null,
  }));
  renderIn(
    <RecordView
      meta={item}
      id="RESIN"
      client={client}
      companyId="co-1"
      records={[item, record('bom'), record('stock-document'), record('sales-shipment')]}
      queries={queries}
      commands={[]}
      commandLabel={(n) => n}
      onAction={vi.fn()}
      onOpenRecord={vi.fn()}
    />,
  );

  const kit = await screen.findByRole('link', { name: /KIT/ });
  expect(kit).toHaveAttribute('href', '/records/bom/KIT');
  expect(document.querySelector('a[href="/records/sales-shipment/SH-1"]')).not.toBeNull();
  expect(document.querySelector('a[href*="SV-1"]')).toBeNull();
  expect(document.querySelector('a[href*="RESIN%7CKIT"]')).toBeNull();
});
