import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { QueryMeta } from '../contracts/types';
import { listParamsFromSearch } from './listParams';
import type { ViewDefinition } from './viewDefinition';

// docs/specs/list-usability-2.md LV56, LV58 (#364) on the REAL generated metadata: an address keeps only what the list
// takes: option filters only with their options, yes/no filters only as true or false, ranges only as ISO dates.

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));

function query(name: string): QueryMeta {
  const q = catalog.queries.find((x) => x.name === name);
  if (!q) throw new Error(`the real metadata has no query ${name}`);
  return q;
}

const view = (name: string, fields: string[]): ViewDefinition => ({
  id: name,
  version: 1,
  kind: 'grid',
  title: { en: 'List', et: 'Loend' },
  query: name,
  filters: fields.map((field) => ({ field })),
});

const openItems = view('open-item.list', ['kind', 'status', 'postingDate', 'dueDate']);
const accounts = view('account.list', ['category', 'blocked', 'directPosting']);

describe('listParamsFromSearch for the lists of list-usability-2 (LV56, LV58)', () => {
  it('open items keep a kind and a due date range from the address and drop what they do not take', () => {
    expect(listParamsFromSearch('?kind=payment&dueDateTo=2026-11-15&blocked=true&kind2=x', query('open-item.list'), openItems)).toEqual({
      kind: 'payment',
      dueDateTo: '2026-11-15',
    });
  });

  it('open items keep a search, a sort they can do, a status and a posting date', () => {
    expect(listParamsFromSearch('?q=tarnija&sort=-partyName&status=closed&postingDateFrom=2026-11-01', query('open-item.list'), openItems)).toEqual({
      q: 'tarnija',
      sort: '-partyName',
      status: 'closed',
      postingDateFrom: '2026-11-01',
    });
  });

  it('open items drop a kind or status that is not an option, a sort they cannot do, the default order and a bad date', () => {
    expect(listParamsFromSearch('?kind=invoice&status=paid&sort=amount&dueDateFrom=1.11.2026', query('open-item.list'), openItems)).toEqual({});
    expect(listParamsFromSearch('?sort=dueDate', query('open-item.list'), openItems)).toEqual({});
    expect(listParamsFromSearch('?sort=-dueDate', query('open-item.list'), openItems)).toEqual({ sort: '-dueDate' });
  });

  it('a yes/no filter keeps true and false and drops anything else', () => {
    expect(listParamsFromSearch('?blocked=true', query('account.list'), accounts)).toEqual({ blocked: 'true' });
    expect(listParamsFromSearch('?blocked=false&directPosting=true', query('account.list'), accounts)).toEqual({ blocked: 'false', directPosting: 'true' });
    expect(listParamsFromSearch('?blocked=yes&directPosting=1', query('account.list'), accounts)).toEqual({});
    expect(listParamsFromSearch('?blocked=True', query('account.list'), accounts)).toEqual({});
  });

  it('the chart of accounts keeps a category option, a search and a sort by name', () => {
    expect(listParamsFromSearch('?category=liability&q=receiv&sort=name', query('account.list'), accounts)).toEqual({ category: 'liability', q: 'receiv', sort: 'name' });
    expect(listParamsFromSearch('?category=Liability', query('account.list'), accounts)).toEqual({});
  });

  it('LV86 (#544): a single-date equality filter keeps an ISO date and drops an invalid date', () => {
    const plan = view('planning.requirements', ['itemNo', 'locationCode', 'asOf']);
    expect(listParamsFromSearch('?itemNo=DOOR&locationCode=PLANT&asOf=2026-12-15', query('planning.requirements'), plan)).toEqual({
      itemNo: 'DOOR',
      locationCode: 'PLANT',
      asOf: '2026-12-15',
    });
    expect(listParamsFromSearch('?itemNo=DOOR&locationCode=PLANT&asOf=2026-02-30', query('planning.requirements'), plan)).toEqual({
      itemNo: 'DOOR',
      locationCode: 'PLANT',
    });
  });
});
