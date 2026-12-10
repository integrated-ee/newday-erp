import type { CommandMeta, ContractCatalog, QueryMeta } from '../contracts/types';
import { contractCatalog, customerCreate, salesPostInvoice } from '../test/fixtures';
import { listCreateAction } from './listCreate';
import type { ViewDefinition } from './viewDefinition';

// docs/specs/ui-permissions.md U69 (#244): a list's New button is an offer like the palette's, so it asks the same
// question: the session's `permitted` (the server's list for the company). Without it, the rule is the palette's
// (`canRun` with known scopes): a create command the metadata lists no scope for, while it lists scopes for other
// commands, is one nobody may run from a screen.

const invoiceListQuery: QueryMeta = {
  name: 'sales.invoice-list',
  label: { en: 'Sales invoices', et: 'Müügiarved' },
  entity: 'sales-invoice',
  columns: [{ name: 'number', type: 'text', required: true, label: { en: 'No.', et: 'Nr' } }],
};

const withScopes = (command: CommandMeta, scopes?: string[]): CommandMeta => {
  const { scopes: _drop, ...rest } = command;
  return scopes ? { ...rest, scopes } : rest;
};

const catalogWith = (customer: CommandMeta, invoice: CommandMeta): ContractCatalog => ({
  ...contractCatalog,
  commands: [customer, invoice],
  queries: [...contractCatalog.queries, invoiceListQuery],
});

const invoiceForm: ViewDefinition = { id: 'sales.invoice', version: 1, kind: 'form', title: { en: 'New sales invoice', et: 'Uus müügiarve' }, command: 'sales.post-invoice' };
const invoiceList: ViewDefinition = { id: 'sales.invoice-list', version: 1, kind: 'grid', title: { en: 'Sales invoices', et: 'Müügiarved' }, query: 'sales.invoice-list', create: { view: 'sales.invoice' } };
const customerList: ViewDefinition = { id: 'customer.list', version: 1, kind: 'grid', title: { en: 'Customers', et: 'Kliendid' }, query: 'customer.list' };
const views = [invoiceForm, invoiceList, customerList];

const scoped = catalogWith(withScopes(customerCreate, ['customer.write']), withScopes(salesPostInvoice, ['sales.post']));
const allScopes = ['customer.write', 'sales.post'];

describe('listCreateAction with the session permitted (U69)', () => {
  it('no New sales invoice when the session does not permit sales.post-invoice, though the scopes cover it', () => {
    expect(listCreateAction(invoiceList, views, scoped, allScopes), 'precondition: scopes alone offer it').toBeDefined();
    expect(listCreateAction(invoiceList, views, scoped, allScopes, (name) => name !== 'sales.post-invoice')).toBeUndefined();
  });

  it('no New customer (the entity.create fallback) when the session does not permit customer.create', () => {
    expect(listCreateAction(customerList, views, scoped, allScopes, (name) => name === 'sales.post-invoice')).toBeUndefined();
  });

  it('the session permitting it is enough, whatever the scopes say', () => {
    const create = listCreateAction(invoiceList, views, scoped, [], (name) => name === 'sales.post-invoice');
    expect(create).toEqual({ command: 'sales.post-invoice', to: '/views/sales.invoice', label: invoiceForm.title });
  });
});

describe('listCreateAction without permitted follows the palette rule (U69)', () => {
  it('a create command without listed scopes is offered even when the metadata lists scopes for others (#319 IC7)', () => {
    // Integration of 2 Dec: #319 removed the "scopes known" rule (worker-only commands are internal and leave the
    // metadata, so every listed command has a scope); a command listed without one may be run and the server decides.
    const catalog = catalogWith(withScopes(customerCreate), withScopes(salesPostInvoice, ['sales.post']));
    expect(listCreateAction(customerList, views, catalog, allScopes)).toBeDefined();
  });

  it('…and is offered when the metadata lists scopes for no command (an older server)', () => {
    const catalog = catalogWith(withScopes(customerCreate), withScopes(salesPostInvoice));
    expect(listCreateAction(customerList, views, catalog, [])).toBeDefined();
  });
});
