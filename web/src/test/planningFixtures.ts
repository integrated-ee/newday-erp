import type { ContractCatalog, FieldMeta, QueryMeta } from '../contracts/types';
import type { ViewDefinition } from '../views/viewDefinition';
import type { LookupOption } from '../widgets/types';

// docs/specs/planning.md P1 (#492) for the web unit tests: the Material requirements grid (planning.requirements) with
// MRP10's rows, its item picker that takes several values (filter-pickers.md section 7, `filterMultiple`) and its two
// required filters (list-usability-2.md section 5, `filterRequired`). QueryMeta does not have the two new members yet;
// the implementation adds `filterMultiple?: string[]` and `filterRequired?: string[]` to it (SIGNATURES.md).

/** The two members the metadata gains (FP70, LV80). */
export interface PlanningQueryMembers {
  filterMultiple?: string[];
  filterRequired?: string[];
}

const dec = (name: string, en: string, et: string): FieldMeta => ({ name, type: 'decimal', required: true, label: { en, et } });

export const requirementsQuery: QueryMeta & PlanningQueryMembers = {
  name: 'planning.requirements',
  label: { en: 'Material requirements', et: 'Materjalivajadus' },
  entity: 'item',
  openField: 'itemNo',
  columns: [
    { name: 'id', type: 'text', required: true, label: { en: 'Id', et: 'Id' }, hints: { hidden: true } },
    { name: 'itemNo', type: 'text', required: true, label: { en: 'Item', et: 'Kaup' } },
    { name: 'level', type: 'integer', required: true, label: { en: 'BOM level', et: 'Koosluse tase' } },
    {
      name: 'kind',
      type: 'enum',
      required: true,
      label: { en: 'Kind', et: 'Liik' },
      options: [
        { value: 'production-component', label: { en: 'Production component', et: 'Tootmise komponent' } },
        { value: 'sales-line', label: { en: 'Sales order line', et: 'Müügitellimuse rida' } },
        { value: 'planned-component', label: { en: 'Planned component', et: 'Planeeritud komponent' } },
        { value: 'safety-stock', label: { en: 'Safety stock', et: 'Kindlustusvaru' } },
      ],
    },
    { name: 'document', type: 'text', required: false, label: { en: 'Document', et: 'Dokument' } },
    { name: 'date', type: 'date', required: true, label: { en: 'Needed on', et: 'Vajalik kuupäeval' } },
    dec('quantity', 'Quantity', 'Kogus'),
    dec('reserved', 'Reserved', 'Reserveeritud'),
    dec('stock', 'From stock', 'Laost'),
    dec('incoming', 'Incoming', 'Saabuv'),
    dec('proposed', 'Proposed', 'Ettepanekuga'),
    dec('uncovered', 'Uncovered', 'Katmata'),
    {
      name: 'status',
      type: 'enum',
      required: true,
      label: { en: 'Status', et: 'Olek' },
      options: [
        { value: 'covered', label: { en: 'Covered', et: 'Kaetud' } },
        { value: 'late', label: { en: 'Late', et: 'Hilineb' } },
        { value: 'proposed', label: { en: 'Proposed', et: 'Ettepanekuga' } },
        { value: 'uncovered', label: { en: 'Uncovered', et: 'Katmata' } },
      ],
    },
    { name: 'locationCode', type: 'text', required: true, label: { en: 'Location', et: 'Ladu' }, hints: { hidden: true } },
    { name: 'asOf', type: 'date', required: true, label: { en: 'Planning date', et: 'Planeerimise kuupäev' } },
    { name: 'horizonDays', type: 'integer', required: true, label: { en: 'Horizon (days)', et: 'Horisont (päeva)' }, hints: { hidden: true } },
    { name: 'basis', type: 'text', required: true, label: { en: 'Plan basis', et: 'Plaani alus' }, hints: { hidden: true } },
  ],
  filters: ['itemNo', 'locationCode', 'asOf', 'horizonDays'],
  ranges: [],
  search: [],
  sortable: [],
  filterLookups: { itemNo: 'item', locationCode: 'location' },
  filterMultiple: ['itemNo'],
  filterRequired: ['itemNo', 'locationCode'],
};

/** The shipped entry (MRP80, navOrder 36; LV89 #544): the item picker, the location picker, and the planning date. */
export const requirementsView: ViewDefinition = {
  id: 'planning.requirements',
  version: 1,
  kind: 'grid',
  title: { en: 'Material requirements', et: 'Materjalivajadus' },
  query: 'planning.requirements',
  filters: [{ field: 'itemNo' }, { field: 'locationCode' }, { field: 'asOf' }],
};

export const planningCatalog = (query: QueryMeta = requirementsQuery): ContractCatalog => ({
  version: '1',
  commands: [],
  queries: [query],
  lookups: [
    { entity: 'item', filters: [] },
    { entity: 'location', filters: [] },
  ],
});

export const DOOR: LookupOption = { id: 'DOOR', label: 'DOOR', detail: 'Door' };
export const BLANK: LookupOption = { id: 'BLANK', label: 'BLANK', detail: 'Door blank 1 × 3 m, 2 mm' };
export const COIL: LookupOption = { id: 'COIL-2000', label: 'COIL-2000', detail: 'Steel coil 2 mm × 2000 mm' };
export const PLANT: LookupOption = { id: 'PLANT', label: 'PLANT', detail: 'Plant' };
export const STORE: LookupOption = { id: 'STORE', label: 'STORE', detail: 'Store' };

const ITEMS = [BLANK, COIL, DOOR];
const LOCATIONS = [PLANT, STORE];

/** The item and location lookups: the option's id or detail starts with the text (upper-cased), in id order. */
export function searchPlanning(entity: string, text: string): LookupOption[] {
  const q = text.trim().toUpperCase();
  const all = entity === 'item' ? ITEMS : entity === 'location' ? LOCATIONS : [];
  return all.filter((o) => q === '' || o.id.toUpperCase().startsWith(q) || (o.detail ?? '').toUpperCase().startsWith(q));
}

const row = (n: number, itemNo: string, level: number, kind: string, document: string, date: string, quantity: number, parts: Partial<Record<'reserved' | 'stock' | 'incoming' | 'proposed' | 'uncovered', number>>, status: string) => ({
  id: `r-${n}`,
  itemNo,
  level,
  kind,
  document,
  date,
  quantity,
  reserved: parts.reserved ?? 0,
  stock: parts.stock ?? 0,
  incoming: parts.incoming ?? 0,
  proposed: parts.proposed ?? 0,
  uncovered: parts.uncovered ?? 0,
  status,
  locationCode: 'PLANT',
  asOf: '2026-12-07',
  horizonDays: 90,
  basis: 'b'.repeat(64),
});

/** MRP10's four rows. */
export const MRP10_ROWS = [
  row(1, 'DOOR', 0, 'sales-line', 'SO-1/1', '2026-12-14', 10, { stock: 2, incoming: 4, proposed: 4 }, 'proposed'),
  row(2, 'BLANK', 1, 'production-component', 'MO-1/1', '2026-12-09', 4, { reserved: 1, incoming: 2, proposed: 1 }, 'proposed'),
  row(3, 'BLANK', 1, 'planned-component', 'P-1/1', '2026-12-12', 4, { proposed: 4 }, 'proposed'),
  row(4, 'COIL-2000', 2, 'planned-component', 'P-2/1', '2026-12-08', 9, { stock: 9 }, 'covered'),
];
