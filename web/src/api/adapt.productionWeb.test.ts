import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import type { FieldMeta } from '../contracts/types';
import { adaptCatalog, adaptCommand, parseJsonExact } from './adapt';

// docs/specs/production-web.md (#517), mechanisms 1 and 2 in the adapter (PW110): scalar lists by `items.kind` and
// object fields as `{object}.{member}` fields.
//
// Declared web types (test-first; production-web.md errata PW-E7):
// - FieldType gains 'text-list' (a text array without a reference) and 'date-list' (a date array);
// - an enum array is `type: 'enum'` with `multiple: true` (check boxes), as a multi reference is `reference` + multiple;
// - a uuid or text array with a reference stays the multi-picker (`reference` + `multiple`);
// - a uuid array without a reference is left out of `fields` (hidden: never shown, never sent);
// - an object member is a field named `{object}.{member}` (a cell of the line in a line), labelled
//   `{object label}: {member label}` per language, tertiary (`hints.importance`) in a line unless the object is required;
// - FieldMeta.keepWhenEmpty: true where the metadata says `keepWhenEmpty: true` (mechanism 3).

type Raw = Record<string, unknown>;
type Widened = FieldMeta & { keepWhenEmpty?: boolean; type: string };

const field = (path: string, kind: string, extra: Raw = {}): Raw => ({
  path,
  kind,
  required: false,
  nullable: true,
  labels: { en: path, et: `${path} (et)` },
  hints: {},
  scale: null,
  options: null,
  ...extra,
});

const command = (name: string, fields: Raw[]): Raw => ({
  name,
  module: 'test',
  tool: name.replace(/[.-]/g, '_'),
  labels: { en: name, et: name },
  hints: {},
  schema: { type: 'object', properties: {} },
  fields,
});

const fieldsOf = (raw: Raw) => adaptCommand(raw).fields as Widened[];
const byName = (fields: Widened[], name: string) => fields.find((f) => f.name === name);

describe('PW110 mechanism 1: scalar lists by items.kind', () => {
  const fields = fieldsOf(
    command('test.lists', [
      field('serialsTop', 'array', { items: { kind: 'text', options: null }, labels: { en: 'Serial numbers', et: 'Seerianumbrid' } }),
      field('nonWorkingDays', 'array', { items: { kind: 'date', options: null } }),
      field('lotAttributes', 'array', {
        items: {
          kind: 'enum',
          options: [
            { value: 'width', label: { en: 'Width', et: 'Laius' } },
            { value: 'thickness', label: { en: 'Thickness', et: 'Paksus' } },
            { value: 'length', label: { en: 'Length', et: 'Pikkus' } },
            { value: 'weight', label: { en: 'Weight', et: 'Kaal' } },
          ],
        },
      }),
      field('countedBy', 'array', { items: { kind: 'uuid', options: null }, reference: 'person' }),
      field('companies', 'array', { items: { kind: 'uuid', options: null } }),
      field('lines', 'array', { required: true, nullable: false }),
      field('lines[].quantity', 'number', { required: true, nullable: false }),
      field('lines[].serials', 'array', { items: { kind: 'text', options: null }, ui: { importance: 'tertiary' } }),
    ]),
  );

  it('a text array without a reference is a text list, top level and in a line', () => {
    expect(byName(fields, 'serialsTop')!.type).toBe('text-list');
    expect(byName(fields, 'serialsTop')!.label).toEqual({ en: 'Serial numbers', et: 'Seerianumbrid' });
    const lines = byName(fields, 'lines')!;
    expect(lines.type).toBe('lines');
    expect(lines.fields!.map((f) => [f.name, f.type])).toEqual([
      ['quantity', 'decimal'],
      ['serials', 'text-list'],
    ]);
  });

  it('a date array is a date list', () => {
    expect(byName(fields, 'nonWorkingDays')!.type).toBe('date-list');
  });

  it('an enum array is a group of check boxes with the option labels in option order', () => {
    const lot = byName(fields, 'lotAttributes')!;
    expect([lot.type, lot.multiple]).toEqual(['enum', true]);
    expect(lot.options!.map((o) => [o.value, o.label.en, o.label.et])).toEqual([
      ['width', 'Width', 'Laius'],
      ['thickness', 'Thickness', 'Paksus'],
      ['length', 'Length', 'Pikkus'],
      ['weight', 'Weight', 'Kaal'],
    ]);
  });

  it('a uuid array with a reference stays the multi-picker; without a lookup it is hidden (not a field)', () => {
    expect(byName(fields, 'countedBy')).toMatchObject({ type: 'reference', multiple: true, reference: { entity: 'person' } });
    expect(byName(fields, 'companies')).toBeUndefined();
  });

  it('a lines array is still a grid, never a list', () => {
    expect(byName(fields, 'lines')!.type).toBe('lines');
  });
});

describe('PW110 mechanism 2: object fields', () => {
  const fields = fieldsOf(
    command('test.objects', [
      field('attributes', 'object', { required: true, nullable: false, labels: { en: 'Dimensions', et: 'Mõõtmed' } }),
      field('attributes.width', 'number', { labels: { en: 'Width', et: 'Laius' } }),
      field('attributes.weight', 'number', { labels: { en: 'Weight', et: 'Kaal' } }),
      field('sources', 'object', { labels: { en: 'Notice run', et: 'Teadete vahemik' } }),
      field('sources.fromNotice', 'integer', { labels: { en: 'From notice', et: 'Alates teatest' } }),
      field('custom', 'object', {}),
      field('labels', 'object', {}),
      field('lines', 'array', { required: true, nullable: false }),
      field('lines[].quantity', 'number', { required: true, nullable: false }),
      field('lines[].forUnit', 'object', { labels: { en: 'For unit', et: 'Ühikule' } }),
      field('lines[].forUnit.itemNo', 'text', { labels: { en: 'Item', et: 'Kaup' }, reference: 'item' }),
      field('lines[].forUnit.serial', 'text', { labels: { en: 'Serial number', et: 'Seerianumber' } }),
    ]),
  );

  it('the members of a top-level object become {object}.{member} fields labelled "{object}: {member}"', () => {
    expect(byName(fields, 'attributes.width')!.label).toEqual({ en: 'Dimensions: Width', et: 'Mõõtmed: Laius' });
    expect(byName(fields, 'attributes.weight')!.type).toBe('decimal');
    expect(byName(fields, 'sources.fromNotice')!.label).toEqual({ en: 'Notice run: From notice', et: 'Teadete vahemik: Alates teatest' });
    expect(byName(fields, 'attributes')).toBeUndefined();
  });

  it('in a line the members are tertiary cells, and a reference inside the object is a picker', () => {
    const cells = byName(fields, 'lines')!.fields!;
    const forItem = cells.find((f) => f.name === 'forUnit.itemNo')!;
    expect(forItem.label).toEqual({ en: 'For unit: Item', et: 'Ühikule: Kaup' });
    expect(forItem.reference).toEqual({ entity: 'item' });
    expect(forItem.hints?.importance).toBe('tertiary');
    expect(cells.find((f) => f.name === 'forUnit.serial')!.label.et).toBe('Ühikule: Seerianumber');
  });

  it('an object with no declared members (a map) and custom are left out as before', () => {
    expect(fields.some((f) => f.name === 'labels' || f.name.startsWith('labels.'))).toBe(false);
    expect(fields.some((f) => f.name === 'custom')).toBe(false);
  });
});

describe('PW113 mechanism 3: keepWhenEmpty reaches the lines field', () => {
  it('is true only where the metadata says so', () => {
    const fields = fieldsOf(
      command('production.change-order', [
        field('components', 'array', { keepWhenEmpty: true }),
        field('components[].itemNo', 'text'),
        field('operations', 'array'),
        field('operations[].operationNo', 'integer'),
      ]),
    );
    expect(byName(fields, 'components')!.keepWhenEmpty).toBe(true);
    expect(byName(fields, 'operations')!.keepWhenEmpty).toBeFalsy();
  });
});

describe('PW110 on the real contracts (contracts/ui-metadata.json, regenerated by the change)', () => {
  const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));
  const commandOf = (name: string) => catalog.commands.find((c) => c.name === name)!;
  const fieldOf = (name: string, path: string) => {
    const [top, cell] = path.split('[].');
    const f = commandOf(name).fields.find((x) => x.name === top) as Widened | undefined;
    return (cell === undefined ? f : (f?.fields?.find((x) => x.name === cell) as Widened | undefined)) as Widened | undefined;
  };

  it.each([
    ['production.post-output', 'lines[].serials', 'text-list'],
    ['production.post-consumption', 'lines[].serials', 'text-list'],
    ['stock.post-receipt', 'lines[].serials', 'text-list'],
    ['production.reserve', 'serials', 'text-list'],
    ['location.create', 'bins', 'text-list'],
    ['overhead-rule.set', 'expenseAccounts', 'text-list'],
    ['identity.define-role', 'permissionSets', 'text-list'],
    ['calendar.create', 'nonWorkingDays', 'date-list'],
    ['calendar.create', 'workingDays', 'enum'],
    ['item.update', 'lotAttributes', 'enum'],
    ['stock.post-count', 'countedBy', 'reference'],
  ])('%s %s is a %s', (command, path, type) => {
    expect(fieldOf(command, path)?.type).toBe(type);
  });

  it('item.update lotAttributes is four check boxes; hidden uuid arrays are not fields', () => {
    expect(fieldOf('item.update', 'lotAttributes')!.multiple).toBe(true);
    expect(fieldOf('item.update', 'lotAttributes')!.options!.map((o) => o.value)).toEqual(['width', 'thickness', 'length', 'weight']);
    expect(fieldOf('identity.assign-role', 'companies')).toBeUndefined();
    expect(fieldOf('project-entry.approve', 'entryIds')).toBeUndefined();
  });

  it('the object members of the M2 and other forms are fields', () => {
    expect(fieldOf('production.post-consumption', 'lines[].forUnit.itemNo')!.reference).toEqual({ entity: 'item' });
    expect(fieldOf('production.post-consumption', 'lines[].forUnit.serial')!.label.en).toBe('For unit: Serial number');
    expect(fieldOf('production.post-output', 'lines[].lotAttributes.width')!.hints?.importance).toBe('tertiary');
    expect(fieldOf('lot.correct-attributes', 'attributes.weight')).toBeDefined();
    expect(fieldOf('cost.adjust', 'sources.fromNotice')).toBeDefined();
    expect(fieldOf('company.set-details', 'address.city')).toBeDefined();
    expect(fieldOf('production.change-order', 'components')!.keepWhenEmpty).toBe(true);
  });
});
