import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { CommandMeta } from '../contracts/types';
import * as permissions from './permissions';
import { canRun } from './permissions';

// docs/specs/slice-4/internal-commands.md IC7 (#280): the commands only platform workers run are internal, so the
// generated metadata (contracts/ui-metadata.json, what GET /contracts serves) has none of them and lists a scope for
// every command it has. The web app therefore decides by the listed scopes alone: the `scopesKnown` rule that hid
// unscoped commands (explain-palette-et decision 10, second rule) is gone.

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));

const WORKER_COMMANDS = [
  'documents.record-rendering',
  'documents.record-render-failure',
  'vat.record-filing-result',
  'e-invoice.receive',
  'e-invoice.record-sent',
  'e-invoice.record-send-failure',
  'e-invoice.record-auto-send-refusal',
  'e-invoice.record-delivery-status',
  'identity.accept-invitation',
  'identity.issue-invitation-link',
];

const command = (name: string, scopes?: string[]): CommandMeta => ({
  name,
  module: 'x',
  label: { en: name, et: name },
  fields: [],
  simulate: false,
  ...(scopes ? { scopes } : {}),
});

describe('internal commands and the web permission rule (IC7)', () => {
  it('the generated metadata lists a scope for every command', () => {
    const unscoped = catalog.commands.filter((c) => (c.scopes?.length ?? 0) === 0).map((c) => c.name);

    expect(catalog.commands.length).toBeGreaterThan(100);
    expect(unscoped, 'commands without a scope must be internal and left out of the metadata').toEqual([]);
  });

  it('the generated metadata has no worker or token service command', () => {
    const names = new Set(catalog.commands.map((c) => c.name));

    expect(WORKER_COMMANDS.filter((n) => names.has(n))).toEqual([]);
    expect(names.has('documents.request-render')).toBe(true);
    expect(names.has('vat.file-return')).toBe(true);
  });

  it('no longer infers anything from unscoped commands: listsScopes is gone', () => {
    expect('listsScopes' in permissions, 'the scopesKnown heuristic must be removed with its helper').toBe(false);
  });

  it('decides by the listed scopes alone', () => {
    expect(canRun(command('documents.request-render', ['documents.write']), ['documents.write'])).toBe(true);
    expect(canRun(command('documents.request-render', ['documents.write']), ['sales.post'])).toBe(false);
    // A command without listed scopes (an older server or a toy catalogue) is offered; the server decides.
    expect(canRun(command('toy.do'), [])).toBe(true);
    expect(canRun(undefined, ['documents.write'])).toBe(false);
  });
});
