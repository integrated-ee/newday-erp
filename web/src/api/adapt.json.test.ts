import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { describe, expect, it } from 'vitest';
import type { FieldMeta } from '../contracts/types';
import { adaptCatalog, adaptCommand, parseJsonExact } from './adapt';

// #1102: the catalog adapter marks a server field of kind `any` as JSON; it stays a text box (`type` 'text').
const field = (path: string, kind: string) => ({ path, kind, required: false, nullable: true, labels: { en: path }, hints: {}, scale: null, options: null });

describe('the catalog adapter on kind `any` (#1102)', () => {
  it('marks it at the top level and in a line, and marks no other kind', () => {
    const { fields } = adaptCommand({
      name: 'sample.configure',
      labels: { en: 'Configure' },
      hints: {},
      schema: { type: 'object', properties: {} },
      fields: [
        field('settings', 'any'),
        field('note', 'text'),
        field('count', 'integer'),
        field('day', 'date'),
        field('active', 'boolean'),
        field('steps', 'array'),
        field('steps[].command', 'text'),
        field('steps[].arguments', 'any'),
      ],
    });
    const by = (list: FieldMeta[], name: string) => list.find((f) => f.name === name)!;
    const steps = by(fields, 'steps').fields!;
    expect(by(fields, 'settings')).toMatchObject({ type: 'text', json: true });
    expect(by(steps, 'arguments')).toMatchObject({ type: 'text', json: true });
    const marked = [...fields, ...steps].filter((f) => f.json !== undefined).map((f) => f.name);
    expect(marked.sort()).toEqual(['arguments', 'settings']);
  });

  it.each(['schedule.create', 'schedule.update'])('marks the step arguments of the real %s, and nothing else of it', (name) => {
    const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));
    const command = catalog.commands.find((c) => c.name === name)!;
    const marked = (fields: FieldMeta[], prefix = ''): string[] =>
      fields.flatMap((f) => [...(f.json ? [`${prefix}${f.name}:${f.type}`] : []), ...marked(f.fields ?? [], `${prefix}${f.name}.`)]);
    expect(marked(command.fields)).toEqual(['steps.arguments:text']);
  });
});
