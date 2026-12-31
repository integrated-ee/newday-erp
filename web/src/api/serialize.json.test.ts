import { describe, expect, it } from 'vitest';
import type { CommandMeta, FieldMeta } from '../contracts/types';
import { serializeCommand } from './serialize';

// #1102: a command field of catalog kind `any` (`json` on its metadata) goes out as the JSON that was typed, not as text.
// The assertions on numbers read the raw body: JSON.parse would hide a lost digit (100.10 read back is 100.1).
const label = { en: 'Field', et: 'Väli' };
const jsonField: FieldMeta = { name: 'settings', type: 'text', required: false, label, json: true };
const plainField: FieldMeta = { name: 'note', type: 'text', required: false, label };
const command: CommandMeta = {
  name: 'sample.configure',
  label,
  fields: [
    jsonField,
    plainField,
    {
      name: 'steps',
      type: 'lines',
      required: true,
      label,
      fields: [
        { name: 'command', type: 'text', required: true, label },
        { name: 'arguments', type: 'text', required: true, label, json: true },
      ],
    },
  ],
} as CommandMeta;

const topLevel = (settings: unknown) => serializeCommand(command, { settings, note: 'n', steps: [] });
const inLine = (value: unknown) => serializeCommand(command, { settings: '', note: 'n', steps: [{ command: 'sample.run', arguments: value }] });

/** Both places a field can stand, each with a reader of its value in the parsed body. */
const places = [
  { place: 'at the top level', send: topLevel, read: (body: string): unknown => JSON.parse(body).settings },
  { place: 'in a line', send: inLine, read: (body: string): unknown => JSON.parse(body).steps[0].arguments },
];

describe.each(places)('a JSON field $place (#1102)', ({ send, read }) => {
  it.each<[string, unknown]>([
    ['{}', {}],
    ['{"overwrite": true}', { overwrite: true }],
    ['{"from":{"days":[1,2,{"x":null}]},"to":[]}', { from: { days: [1, 2, { x: null }] }, to: [] }],
    ['[1, "two", false]', [1, 'two', false]],
    ['  {"a": 1}\n', { a: 1 }],
    ['{\n  "a": 1\n}', { a: 1 }],
    ['true', true],
    ['12', 12],
    ['null', null],
    ['"quoted"', 'quoted'],
    ['{"code":"007","amount":"100.10","text":"a \\"b\\" {}"}', { code: '007', amount: '100.10', text: 'a "b" {}' }],
  ])('sends %s as that JSON value', (typed, expected) => {
    expect(read(send(typed))).toStrictEqual(expected);
  });

  it.each(['100.10', '0.000000', '12345678901234567.89', '12345678901234567890', '-0.50', '1e3'])('keeps the number literal %s exactly as typed', (literal) => {
    const compact = send(`{"amount": ${literal}, "list": [${literal}]}`).replace(/\s/g, '');
    expect(compact).toContain(`{"amount":${literal},"list":[${literal}]}`);
  });

  it.each(['{overwrite: true}', '{"a": 1', "{'a': 1}", '{"a": 1,}', '{"a": 01}', '{} {}', 'monthly', 'NaN'])('sends %s, which is not valid JSON, as the text typed', (typed) => {
    expect(read(send(typed))).toBe(typed);
  });

  it('sends a prefilled value as that value', () => {
    const stored = { overwrite: true, days: 30, nested: { codes: ['A1', '007'], none: null } };
    expect(read(send(stored))).toStrictEqual(stored);
    expect(read(send({}))).toStrictEqual({});
  });
});

describe('what #1102 leaves as it was', () => {
  it.each(['', null, undefined])('an empty JSON field (%s) goes out as an empty text field does', (empty) => {
    const without = { ...command, fields: command.fields.map((f) => stripJson(f)) };
    const payload = { settings: empty, note: 'n', steps: [{ command: 'sample.run', arguments: empty }] };
    expect(serializeCommand(command, payload)).toBe(serializeCommand(without, payload));
  });

  it('an optional JSON field left empty is null, not an empty string or an object', () => {
    expect(JSON.parse(topLevel('')).settings).toBeNull();
  });

  it.each(['{}', '{"overwrite": true}', '[1]', '12', 'true', 'null'])('a plain text field with %s typed is sent as that text', (typed) => {
    const body = JSON.parse(serializeCommand(command, { settings: '{}', note: typed, steps: [{ command: typed, arguments: '{}' }] }));
    expect(body).toStrictEqual({ settings: {}, note: typed, steps: [{ command: typed, arguments: {} }] });
  });
});

function stripJson({ json: _json, ...field }: FieldMeta): FieldMeta {
  return field.fields ? { ...field, fields: field.fields.map(stripJson) } : field;
}
