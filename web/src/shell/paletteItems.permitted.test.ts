import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import { DEV_USERS } from '../auth/devUsers';
import type { ViewDefinition } from '../views/viewDefinition';
import { paletteEntries } from './paletteItems';
import { searchPalette } from './paletteSearch';

// docs/specs/ui-permissions.md U68 (#244), on the real generated contracts: the palette lists what the session
// permits (the server's list for the company), not what the token's scopes cover. accountant@dev's token covers
// bank-statement.import through payment.post; her role does not allow it, so she must not be offered it.

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));
const accountantScopes = DEV_USERS.find((u) => u.email === 'accountant@dev')!.scopes;

const views: ViewDefinition[] = [
  { id: 'sales.invoice', version: 1, kind: 'form', title: { en: 'New sales invoice', et: 'Uus müügiarve' }, command: 'sales.post-invoice' },
  { id: 'bank.import', version: 1, kind: 'form', title: { en: 'Import a bank statement', et: 'Impordi väljavõte' }, command: 'bank-statement.import' },
];

const listed = new Set(['customer.create', 'payment.record-received', 'sales.post-credit-memo', 'sales.post-invoice', 'settlement.apply-payment']);
const permitted = (name: string) => listed.has(name);

const entries = () => paletteEntries({ views, commands: catalog.commands, userScopes: accountantScopes, developer: false, permitted });
const ids = () => entries().map((e) => e.id);

describe('paletteEntries with the session permitted (U68)', () => {
  it('precondition: on scopes alone the accountant would be offered the bank statement form', () => {
    const byScopes = paletteEntries({ views, commands: catalog.commands, userScopes: accountantScopes, developer: false }).map((e) => e.id);
    expect(byScopes).toContain('view:bank.import');
  });

  it('leaves out a form view and a command the session does not permit, though the scopes cover them', () => {
    expect(ids()).not.toContain('view:bank.import');
    expect(ids()).not.toContain('bank-statement.import');
    expect(ids()).not.toContain('payment-file.create');
    expect(ids()).not.toContain('bank-entry.match-payment');
  });

  it('keeps what the session permits', () => {
    expect(ids()).toContain('view:sales.invoice');
    expect(ids()).toContain('payment.record-received');
    expect(ids()).toContain('customer.create');
  });

  it('every offered command is permitted (property over the real catalogue)', () => {
    const commandNames = new Set(catalog.commands.map((c) => c.name));
    const offered = entries()
      .map((e) => (e.id.startsWith('view:') ? views.find((v) => `view:${v.id}` === e.id)?.command : e.id))
      .filter((name): name is string => name !== undefined && commandNames.has(name));
    expect(offered.filter((name) => !permitted(name))).toEqual([]);
  });

  it('searching "bank statement" offers no bank statement entry', () => {
    const found = searchPalette(entries(), 'bank statement', 'en').map((e) => e.id);
    expect(found.filter((id) => /bank-statement|bank\.import/.test(id))).toEqual([]);
  });
});
