import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { adaptCatalog, parseJsonExact } from './adapt';

// docs/specs/operations-web.md (#504): the UI metadata's three new members reach the web's catalog as they are —
// `queries[].openField` (OW17, OW95), `limits.planMaxSteps` (OW58, OW59: the running kernel's number, never a copied
// one) and a record action's `each` { query, filters, rowPrefill, asked } (OW55). The shipped metadata is the input,
// with the members added, so the test does not depend on which queries the server already marks.
//
// Proposed types (SIGNATURES.md): QueryMeta.openField?: string; ContractCatalog.limits?: { planMaxSteps: number };
// RecordAction.each?: { query: string; filters: Record<string, string>; rowPrefill: Record<string, string>; asked: string[] }.

type Raw = {
  queries: { name: string; columns: { name: string }[]; openField?: string }[];
  records?: { entity: string; actions?: { command: string; each?: unknown }[] }[];
  limits?: unknown;
};

const shipped = (): Raw => parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')) as Raw;

type Widened = {
  limits?: { planMaxSteps: number };
  queries: { name: string; openField?: string }[];
  records?: { entity: string; actions?: { command: string; each?: { query: string; filters: Record<string, string>; rowPrefill: Record<string, string>; asked: string[] } }[] }[];
};

const adapt = (raw: Raw) => adaptCatalog(raw) as unknown as Widened;

describe('OW59 limits.planMaxSteps', () => {
  it('is the metadata number, whatever it is', () => {
    const raw = shipped();
    raw.limits = { planMaxSteps: 137 };

    expect(adapt(raw).limits).toEqual({ planMaxSteps: 137 });
  });

  it('absent in the metadata stays absent: the web never supplies 250 of its own', () => {
    const raw = shipped();
    delete raw.limits;

    expect(adapt(raw).limits?.planMaxSteps).toBeUndefined();
  });
});

describe('OW17 queries[].openField', () => {
  it('is kept on the query that has it and absent on the others', () => {
    const raw = shipped();
    const marked = raw.queries.find((q) => q.columns.length > 1)!;
    marked.openField = marked.columns[1]!.name;

    const catalog = adapt(raw);

    expect(catalog.queries.find((q) => q.name === marked.name)!.openField).toBe(marked.columns[1]!.name);
    expect(catalog.queries.filter((q) => q.openField !== undefined).map((q) => q.name)).toContain(marked.name);
    expect(catalog.queries.find((q) => q.name !== marked.name && raw.queries.find((r) => r.name === q.name)?.openField === undefined)?.openField).toBeUndefined();
  });
});

describe('OW55 a record action with each', () => {
  it('keeps query, filters, rowPrefill and asked', () => {
    const raw = shipped();
    const record = raw.records!.find((r) => (r.actions?.length ?? 0) > 0)!;
    const each = {
      query: 'standard-cost.version-items',
      filters: { versionCode: '$self', costingMethod: 'standard', active: 'false' },
      rowPrefill: { itemNo: '$row.itemNo', versionCode: '$self' },
      asked: ['postingDate'],
    };
    record.actions![0]!.each = each;

    const action = adapt(raw).records!.find((r) => r.entity === record.entity)!.actions!.find((a) => a.command === record.actions![0]!.command)!;

    expect(action.each).toEqual(each);
  });
});
