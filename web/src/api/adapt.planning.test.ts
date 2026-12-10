import { adaptQuery } from './adapt';

// docs/specs/filter-pickers.md FP70 and list-usability-2.md LV80 (#492): which filters take several values
// (`filterMultiple`) and which must be filled in before the grid reads (`filterRequired`) come from the generated
// metadata, as `filterLookups` does (FP43): only texts that name a filter of the query are kept; an older server sends
// neither. QueryMeta gains `filterMultiple?: string[]` and `filterRequired?: string[]`.

type WithNew = { filterMultiple?: string[]; filterRequired?: string[] };

const raw = {
  name: 'planning.requirements',
  label: { en: 'Material requirements', et: 'Materjalivajadus' },
  entity: 'item',
  columns: [],
  filters: ['itemNo', 'locationCode', 'asOf', 'horizonDays'],
  ranges: [],
  search: [],
  sortable: [],
  filterLookups: { itemNo: 'item', locationCode: 'location' },
  filterMultiple: ['itemNo'],
  filterRequired: ['itemNo', 'locationCode'],
  openField: 'itemNo',
};

const adapted = (value: object) => adaptQuery(value as Parameters<typeof adaptQuery>[0]) as ReturnType<typeof adaptQuery> & WithNew;

describe('adaptQuery: filterMultiple (FP70) and filterRequired (LV80)', () => {
  it('reads both lists in the query\'s order', () => {
    const query = adapted(raw);
    expect(query.filterMultiple).toEqual(['itemNo']);
    expect(query.filterRequired).toEqual(['itemNo', 'locationCode']);
    expect(query.filterLookups).toEqual({ itemNo: 'item', locationCode: 'location' });
  });

  it('drops an entry that names no filter of the query, and anything that is not a text', () => {
    const query = adapted({ ...raw, filterMultiple: ['itemNo', 'ghost', 7, ''], filterRequired: ['locationCode', 'nothing', null] });
    expect(query.filterMultiple).toEqual(['itemNo']);
    expect(query.filterRequired).toEqual(['locationCode']);
  });

  it('reads an older server without them as none', () => {
    const { filterMultiple: _m, filterRequired: _r, ...older } = raw;
    const query = adapted(older);
    expect(query.filterMultiple ?? []).toEqual([]);
    expect(query.filterRequired ?? []).toEqual([]);
  });
});
