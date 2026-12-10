import type { FieldMeta, QueryMeta } from '../contracts/types';
import { recordHref } from './recordModel';

// docs/specs/operations-web.md (#504) "OpenField" and "[Link] on the stock ledger": a row opens the record named by
// its query's `openField` member (OW17: stock.on-hand → item/SCANNER, never item/{row id}); an empty or null value
// makes the row no link (OW17a); when the openField member carries a link hint, the entity comes from the link's
// entity field and the id from its id field, and an empty entity makes the row no link (OW19). Without openField the
// row's `id` opens the query's entity, as before (LU56).
//
// Proposed signature (SIGNATURES.md): recordHref(entity, row, query?: { openField?: string; columns: FieldMeta[] }).
// Until it exists the third argument is passed through a widened function type, so this file type-checks today.

type OpenQuery = Pick<QueryMeta, 'columns'> & { openField?: string };
const href = recordHref as (entity: string, row: Record<string, unknown>, query?: OpenQuery) => string | undefined;

const text = (name: string, hints?: FieldMeta['hints']): FieldMeta => ({ name, type: 'text', required: false, label: { en: name, et: name }, ...(hints ? { hints } : {}) });

const onHand: OpenQuery = {
  openField: 'itemNo',
  columns: [text('itemNo'), text('locationCode'), text('binCode'), text('serialNo')],
};

const ledger: OpenQuery = {
  openField: 'documentNo',
  columns: [text('postingDate'), text('documentNo', { link: { entityField: 'documentEntity', idField: 'documentNo' } }), text('documentEntity', { hidden: true }), text('kind')],
};

describe('OW17 a row with an openField opens that record', () => {
  it('the S-2 row of stock.on-hand opens item/SCANNER, not item/{row id}', () => {
    const row = { id: 'c1:SCANNER:MAIN:A-02::S-2', itemNo: 'SCANNER', locationCode: 'MAIN', binCode: 'A-02', serialNo: 'S-2' };

    expect(href('item', row, onHand)).toBe('/records/item/SCANNER');
  });

  it('the value is URL-encoded as an id', () => {
    expect(href('item', { id: 'x', itemNo: 'TABLE/P 1' }, onHand)).toBe(`/records/item/${encodeURIComponent('TABLE/P 1')}`);
  });

  it('bom.where-used opens the BOM of the row item', () => {
    const whereUsed: OpenQuery = { openField: 'itemNo', columns: [text('componentItemNo'), text('itemNo'), text('versionCode')] };

    expect(href('bom', { id: 'RESIN|KIT|V1', componentItemNo: 'RESIN', itemNo: 'KIT', versionCode: 'V1' }, whereUsed)).toBe('/records/bom/KIT');
  });
});

describe('OW17a an empty openField value is no link', () => {
  it.each([[''], [null], [undefined]])('itemNo %p: no link, though the row has an id', (value) => {
    expect(href('item', { id: 'row-1', itemNo: value }, onHand)).toBeUndefined();
  });
});

describe('OW19 the stock ledger opens the document record named by the link', () => {
  it('a transfer line opens stock-document/ST-3', () => {
    const row = { id: 'c1:WIDGET:SHOP:3:1', postingDate: '2026-11-10', documentNo: 'ST-3', documentEntity: 'stock-document', kind: 'transfer-in' };

    expect(href('stock-document', row, ledger)).toBe('/records/stock-document/ST-3');
  });

  it('a shipment line opens sales-shipment/SH-1 and a receipt line purchase-receipt/GR-1, whatever the query entity', () => {
    expect(href('stock-document', { id: 'a', documentNo: 'SH-1', documentEntity: 'sales-shipment', kind: 'shipment' }, ledger)).toBe('/records/sales-shipment/SH-1');
    expect(href('stock-document', { id: 'b', documentNo: 'GR-1', documentEntity: 'purchase-receipt', kind: 'purchase-receipt' }, ledger)).toBe('/records/purchase-receipt/GR-1');
  });

  it('a standard revaluation (no record: empty entity) is no link', () => {
    expect(href('stock-document', { id: 'c', documentNo: 'SV-1', documentEntity: '', kind: 'standard-revaluation' }, ledger)).toBeUndefined();
    expect(href('stock-document', { id: 'd', documentNo: 'SV-2', documentEntity: null, kind: 'standard-revaluation' }, ledger)).toBeUndefined();
  });
});

describe('without an openField the row id opens the query entity (unchanged, LU56)', () => {
  it('row.id, and no link without one', () => {
    const plain: OpenQuery = { columns: [text('no')] };

    expect(href('item', { id: 'WIDGET', no: 'WIDGET' }, plain)).toBe('/records/item/WIDGET');
    expect(href('item', { id: 'WIDGET', no: 'WIDGET' })).toBe('/records/item/WIDGET');
    expect(href('item', { no: 'WIDGET' }, plain)).toBeUndefined();
  });
});
