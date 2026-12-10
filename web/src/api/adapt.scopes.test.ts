import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { adaptCatalog, adaptCommand, parseJsonExact } from './adapt';

// #221: the generated UI metadata names the scope each command needs (from the server's scope catalog), so a
// list shows its create button only to users who may run the command. The adapter keeps those scopes.

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));
const scopesOf = (name: string) => catalog.commands.find((c) => c.name === name)?.scopes;

describe('adaptCatalog: command scopes (#221)', () => {
  it('reads the scopes the generated metadata names', () => {
    expect(scopesOf('sales.post-invoice')).toEqual(['sales.post']);
    expect(scopesOf('customer.create')).toEqual(['customer.write']);
    expect(scopesOf('company.create')).toEqual(['setup.admin']);
  });

  it('keeps only text scopes, and none when the metadata names none', () => {
    expect(adaptCommand({ name: 'x.create', scopes: ['a.write', 7, null] }).scopes).toEqual(['a.write']);
    expect(adaptCommand({ name: 'x.create' }).scopes).toBeUndefined();
  });
});
