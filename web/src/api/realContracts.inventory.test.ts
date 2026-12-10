import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import type { CommandMeta, FieldMeta } from '../contracts/types';
import { adaptCatalog, parseJsonExact } from './adapt';
import { serializeCommand } from './serialize';

// The web app on the REAL inventory contracts (review of PR #472, #194 M2). contracts/ui-metadata.json is generated
// from the C# records; stock.post-count's countedBy is the first array of references, and it must reach the form as a
// multi-picker and the server as an array of person ids.

const uiMetadataText = readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8');
const rawMetadata = parseJsonExact(uiMetadataText) as { commands: { name: string; fields: { path: string; kind: string; reference?: string | null }[] }[] };
const catalog = adaptCatalog(parseJsonExact(uiMetadataText));

function command(name: string): CommandMeta {
  const c = catalog.commands.find((x) => x.name === name);
  if (!c) throw new Error(`the real metadata has no command ${name}`);
  return c;
}
function field(c: CommandMeta, name: string): FieldMeta {
  const f = c.fields.find((x) => x.name === name);
  if (!f) throw new Error(`${c.name} has no field ${name}; it has ${c.fields.map((x) => x.name).join(', ')}`);
  return f;
}

/** Every adapted field, lines included, as "command.path". */
function allFields(): { path: string; field: FieldMeta & { multiple?: boolean } }[] {
  const out: { path: string; field: FieldMeta & { multiple?: boolean } }[] = [];
  const walk = (prefix: string, fields: readonly FieldMeta[]) => {
    for (const f of fields) {
      out.push({ path: `${prefix}.${f.name}`, field: f });
      if (f.fields) walk(`${prefix}.${f.name}[]`, f.fields);
    }
  };
  for (const c of catalog.commands) walk(c.name, c.fields);
  return out;
}

describe('real contracts: stock.post-count countedBy', () => {
  it('is a required multi-reference to person, labelled as the spec says', () => {
    expect(field(command('stock.post-count'), 'countedBy')).toMatchObject({
      type: 'reference',
      reference: { entity: 'person' },
      multiple: true,
      required: true,
      label: { en: 'Counted by', et: 'Loendajad' },
    });
  });

  it('is serialized as an array of the picked person ids', () => {
    const json = serializeCommand(command('stock.post-count'), {
      commandId: '7d4f1c1e-3f52-4c3e-9a51-0f6d2d0b8a11',
      postingDate: '2026-11-30',
      locationCode: 'MAIN',
      countDate: '2026-11-30',
      countedBy: [
        { id: '0a0a0a0a-0000-4000-8000-00000000aa01', label: 'Anna' },
        { id: '0a0a0a0a-0000-4000-8000-00000000aa02', label: 'Jaan' },
      ],
      reason: 'Month-end count',
      lines: [],
    });
    const parsed = JSON.parse(json) as Record<string, unknown>;
    expect(parsed.countedBy).toEqual(['0a0a0a0a-0000-4000-8000-00000000aa01', '0a0a0a0a-0000-4000-8000-00000000aa02']);
  });
});

describe('real contracts: arrays of references', () => {
  it('the arrays of references are stock.post-count.countedBy, standard-cost.roll-up.itemNos (#504 OW54) and planning.save-proposals.scope.itemNo (#492)', () => {
    // A new array of references needs the multi-picker; this list makes the next one visible. Planning P3 adds the saved
    // plan's items (scope.itemNo), which Save proposals prefills from the grid's item filter.
    const arrays = rawMetadata.commands
      .flatMap((c) => c.fields.filter((f) => f.kind === 'array' && f.reference).map((f) => `${c.name}.${f.path}`))
      .sort();
    expect(arrays).toEqual(['planning.save-proposals.scope.itemNo', 'standard-cost.roll-up.itemNos', 'stock.post-count.countedBy']);
  });

  it('the adapter makes exactly those fields multi-references; the other multiple fields are enum check-box groups', () => {
    const multiple = allFields().filter((x) => x.field.multiple === true);
    // production-web.md PW110 mechanism 1 (erratum PW-E7): an enum array is `type: 'enum'` with `multiple: true`.
    expect(multiple.filter((x) => x.field.type === 'reference').map((x) => x.path).sort()).toEqual(['planning.save-proposals.scope.itemNo', 'standard-cost.roll-up.itemNos', 'stock.post-count.countedBy']);
    expect(multiple.filter((x) => x.field.type === 'enum').map((x) => x.path).sort()).toEqual([
      'calendar.create.workingDays',
      'calendar.update.workingDays',
      'item.create.lotAttributes',
      'item.update.lotAttributes',
    ]);
    expect(multiple.every((x) => x.field.type === 'reference' || x.field.type === 'enum')).toBe(true);
  });
});
