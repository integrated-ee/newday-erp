import type { FieldMeta } from '../contracts/types';
import { adaptCommand } from './adapt';
import { serializeCommand } from './serialize';

// Review of PR #472 (#194, M2): the web adapter learns arrays of references. The metadata describes `countedBy` of
// stock.post-count as `kind: "array"` with `reference: "person"` (the REST schema: an array of strings with
// `x-reference: "person"`). The form shows it as a multi-picker - a reference field with `multiple: true` - and the
// serializer sends the picked ids as a JSON array. Before this, the field was an array the widgets could not edit, so
// a person could not post a count from the web.

const field = (path: string, kind: string, extra: Record<string, unknown> = {}) => ({
  path,
  kind,
  required: true,
  nullable: false,
  labels: { en: path, et: path },
  hints: {},
  scale: null,
  options: null,
  ...extra,
});

const raw = (name: string, fields: unknown[], properties: Record<string, unknown> = {}) =>
  ({
    name,
    module: name.split('.')[0],
    tool: name.replace(/[.-]/g, '_'),
    labels: { en: name, et: name },
    hints: {},
    schema: { type: 'object', properties: { commandId: { type: 'string', format: 'uuid' }, ...properties } },
    fields,
  }) as unknown as Parameters<typeof adaptCommand>[0];

const named = (fields: readonly FieldMeta[], name: string) => {
  const f = fields.find((x) => x.name === name);
  if (!f) throw new Error(`no field ${name}; there are ${fields.map((x) => x.name).join(', ')}`);
  return f;
};

/** A stock.post-count shaped command: countedBy is an array of person references, reason plain text. */
const countCommand = () =>
  adaptCommand(
    raw(
      'stock.post-count',
      [field('countedBy', 'array', { reference: 'person', labels: { en: 'Counted by', et: 'Loendajad' } }), field('reason', 'text')],
      {
        countedBy: { type: 'array', items: { type: 'string' }, 'x-reference': 'person' },
        reason: { type: 'string' },
      },
    ),
  );

describe('adaptCommand: an array with a reference is a multi-reference field', () => {
  it('countedBy (array, reference person) becomes a reference to person that takes several values', () => {
    const countedBy = named(countCommand().fields, 'countedBy');
    expect(countedBy).toMatchObject({
      type: 'reference',
      reference: { entity: 'person' },
      multiple: true,
      required: true,
      label: { en: 'Counted by', et: 'Loendajad' },
    });
  });

  it('a single reference stays single (no `multiple`)', () => {
    const command = adaptCommand(raw('customer.create', [field('postingGroup', 'text', { reference: 'customer-posting-group' })]));
    const postingGroup = named(command.fields, 'postingGroup') as FieldMeta & { multiple?: boolean };
    expect(postingGroup.type).toBe('reference');
    expect(postingGroup.multiple ?? false, 'a text reference is one value').toBe(false);
  });

  it('an array WITHOUT a reference is not turned into a picker', () => {
    const command = adaptCommand(raw('x.do', [field('tags', 'array', { required: false })], { tags: { type: 'array', items: { type: 'string' } } }));
    const tags = command.fields.find((f) => f.name === 'tags') as (FieldMeta & { multiple?: boolean }) | undefined;
    expect(tags?.type === 'reference', 'only the metadata reference makes a lookup').toBe(false);
  });
});

describe('serializeCommand: a multi-reference is sent as an array of ids', () => {
  it('picked lookup options become an array of their ids, in the order picked', () => {
    const json = serializeCommand(countCommand(), {
      commandId: '7d4f1c1e-3f52-4c3e-9a51-0f6d2d0b8a11',
      countedBy: [
        { id: '0a0a0a0a-0000-4000-8000-00000000aa02', label: 'Jaan' },
        { id: '0a0a0a0a-0000-4000-8000-00000000aa01', label: 'Anna' },
      ],
      reason: 'Month-end count',
    });
    const parsed = JSON.parse(json) as Record<string, unknown>;
    expect(parsed.countedBy).toEqual(['0a0a0a0a-0000-4000-8000-00000000aa02', '0a0a0a0a-0000-4000-8000-00000000aa01']);
    expect(json).not.toContain('Jaan');
    expect(json).not.toContain('Anna');
  });

  it('plain ids are sent as they are, and one pick is still an array', () => {
    const parsed = JSON.parse(
      serializeCommand(countCommand(), { commandId: '7d4f1c1e-3f52-4c3e-9a51-0f6d2d0b8a11', countedBy: ['p-1'], reason: 'r' }),
    ) as Record<string, unknown>;
    expect(parsed.countedBy).toEqual(['p-1']);

    const one = JSON.parse(
      serializeCommand(countCommand(), { commandId: '7d4f1c1e-3f52-4c3e-9a51-0f6d2d0b8a11', countedBy: [{ id: 'p-1', label: 'Anna' }], reason: 'r' }),
    ) as Record<string, unknown>;
    expect(Array.isArray(one.countedBy), 'a single pick of a multi-reference is still an array').toBe(true);
    expect(one.countedBy).toEqual(['p-1']);
  });
});
