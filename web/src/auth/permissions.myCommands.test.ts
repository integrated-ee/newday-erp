import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import { DEV_USERS } from './devUsers';
import { permittedBy } from './permissions';

// docs/specs/ui-permissions.md U66 (#244): the web app offers what the server's list (GET /me/commands) says the
// person may run in the company, not what the token's scopes cover. The QA case: accountant@dev's token carries
// payment.post (her Bookkeeping role overlaps it), and payment.post covers bank-statement.import, which her role does
// not allow. Without the list (an older server) the scope rule of explain-palette-et E25 still applies.

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));
const accountantScopes = DEV_USERS.find((u) => u.email === 'accountant@dev')!.scopes;

/** What the server lists for the accountant in the demo company: Bookkeeping, not bank or setup. */
const accountantList = ['customer.create', 'payment.record-received', 'sales.post-credit-memo', 'sales.post-invoice', 'settlement.apply-payment'];

describe('permittedBy with the server list (U66)', () => {
  const permitted = (name: string) => permittedBy(catalog.commands, accountantScopes, accountantList)(name);

  it('allows the listed catalogue commands', () => {
    for (const name of accountantList) expect(permitted(name), name).toBe(true);
  });

  it('refuses a command her scopes cover but the list leaves out (bank-statement.import, payment-file.create)', () => {
    expect(accountantScopes, 'precondition: the token covers the bank commands').toContain('payment.post');
    expect(permitted('bank-statement.import')).toBe(false);
    expect(permitted('payment-file.create')).toBe(false);
    expect(permitted('bank-entry.match-payment')).toBe(false);
  });

  it('refuses a listed name that is not in the catalogue (nothing to render it from)', () => {
    const withUnknown = permittedBy(catalog.commands, accountantScopes, [...accountantList, 'nosuch.command']);
    expect(withUnknown('nosuch.command')).toBe(false);
  });

  it('the list decides, not the scopes: a listed command is allowed, an unlisted one is not, whatever the token says', () => {
    // An admin-like token, but the server lists only sales.post-invoice for this company (e.g. a role for one company).
    const adminScopes = DEV_USERS.find((u) => u.email === 'admin@dev')!.scopes;
    const narrow = permittedBy(catalog.commands, adminScopes, ['sales.post-invoice']);
    expect(narrow('sales.post-invoice')).toBe(true);
    expect(narrow('account.create')).toBe(false);
    expect(narrow('customer.create')).toBe(false);
  });

  it('an empty list allows nothing', () => {
    const none = permittedBy(catalog.commands, accountantScopes, []);
    expect(catalog.commands.filter((c) => none(c.name))).toEqual([]);
  });
});

describe('permittedBy without the server list falls back to the scope rule (E25)', () => {
  const permitted = (name: string) => permittedBy(catalog.commands, accountantScopes, null)(name);

  it('scopes decide: bank-statement.import is offered on scopes alone, account.create is not', () => {
    expect(permitted('bank-statement.import')).toBe(true);
    expect(permitted('sales.post-invoice')).toBe(true);
    expect(permitted('account.create')).toBe(false);
  });

  it('a command no scope covers is not offered (the metadata lists scopes)', () => {
    expect(permitted('documents.record-rendering')).toBe(false);
  });
});
