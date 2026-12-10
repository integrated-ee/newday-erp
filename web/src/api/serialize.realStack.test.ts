import type { CommandMeta, FieldMeta } from '../contracts/types';
import { serializeCommand } from './serialize';

// What an empty field becomes on the wire against the real server (spec U7, C3).
// The server's JSON contract refuses `null` for a required string with a generic schema error, so the
// person would never see the command's own refusal ("customer.name-required" on the Name field with
// its message). Sending "" for a required text lets the command's validator answer. Everything else
// that is empty must stay null: an optional text "" is "not given" (the server must not store an empty
// VAT number), and a required number or enum has no meaningful "" — sending one would be a schema error
// of a different kind, or worse, be read as a value.

const label = { en: 'x', et: 'x' };
const field = (name: string, type: FieldMeta['type'], required: boolean, extra: Partial<FieldMeta> = {}): FieldMeta => ({
  name,
  type,
  required,
  label,
  ...extra,
});

const command: CommandMeta = {
  name: 'test.command',
  module: 'test',
  label: { en: 'Test', et: 'Test' },
  fields: [
    field('name', 'text', true),
    field('vatNumber', 'text', false),
    field('paymentTermsDays', 'integer', true),
    field('kind', 'enum', true, { options: [{ value: 'A', label }] }),
  ],
} as CommandMeta;

const parse = (payload: Record<string, unknown>) => JSON.parse(serializeCommand(command, payload)) as Record<string, unknown>;

describe('serializeCommand on the real stack: empty fields', () => {
  it.each([
    ['""', ''],
    ['null', null],
    ['undefined', undefined],
  ])('a required text left %s goes out as "", so the server answers with its own typed error', (_, value) => {
    expect(parse({ name: value }).name).toBe('');
  });

  it('a required text with a value is written as typed', () => {
    expect(parse({ name: 'Põhja Puit OÜ' }).name).toBe('Põhja Puit OÜ');
  });

  it('an optional text left "" stays null: not given is not an empty value', () => {
    expect(parse({ vatNumber: '' }).vatNumber).toBeNull();
  });

  it('a required number left "" stays null, never "" or 0', () => {
    expect(parse({ paymentTermsDays: '' }).paymentTermsDays).toBeNull();
  });

  it('a required enum left "" stays null, never ""', () => {
    expect(parse({ kind: '' }).kind).toBeNull();
  });
});
