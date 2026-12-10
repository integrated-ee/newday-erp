import type { CommandMeta, ContractCatalog, QueryMeta } from '../contracts/types';
import { usableViews } from '../shell/session';
import { contractCatalog, customerCreate, salesPostInvoice } from '../test/fixtures';
import { listCreateAction } from './listCreate';
import { validateView, type ViewDefinition, type ViewIssue } from './viewDefinition';

// #221: a grid view may name the form view that creates its rows, `"create": { "view": "<form view id>" }`.
// Sales invoices are created by sales.post-invoice through the designed form `sales.invoice`, so the
// `<entity>.create` convention (ADR 0009 item 10) finds nothing for them; the named form fixes that.
// validateView checks the named view exists and is a form; the button is labelled with the form's title and
// shown only if the user's scopes allow the form's command. Customers keep `customer.create` as the fallback.

const invoiceListQuery: QueryMeta = {
  name: 'sales.invoice-list',
  label: { en: 'Sales invoices', et: 'Müügiarved' },
  entity: 'sales-invoice',
  columns: [
    { name: 'id', type: 'id', required: true, label: { en: 'Id', et: 'Id' } },
    { name: 'number', type: 'text', required: true, label: { en: 'No.', et: 'Nr' } },
  ],
};

/** The fixture catalog plus the invoice list, with the scopes each command needs. */
const withScopes = (command: CommandMeta, scopes: string[]): CommandMeta => ({ ...command, scopes });
const catalog: ContractCatalog = {
  ...contractCatalog,
  commands: [withScopes(customerCreate, ['customers.write']), withScopes(salesPostInvoice, ['sales.post'])],
  queries: [...contractCatalog.queries, invoiceListQuery],
};

const invoiceForm: ViewDefinition = {
  id: 'sales.invoice',
  version: 1,
  kind: 'form',
  title: { en: 'New sales invoice', et: 'Uus müügiarve' },
  command: 'sales.post-invoice',
};

const invoiceList: ViewDefinition = {
  id: 'sales.invoice-list',
  version: 1,
  kind: 'grid',
  title: { en: 'Sales invoices', et: 'Müügiarved' },
  query: 'sales.invoice-list',
  create: { view: 'sales.invoice' },
};

const customerList: ViewDefinition = {
  id: 'customer.list',
  version: 1,
  kind: 'grid',
  title: { en: 'Customers', et: 'Kliendid' },
  query: 'customer.list',
};

const allViews: ViewDefinition[] = [invoiceForm, invoiceList, customerList];

const withCreate = (create: unknown): unknown => ({ ...invoiceList, create });
const issuesAt = (list: ViewIssue[], path: string) => list.filter((i) => i.path === path);

describe('validateView: a grid names the form that creates its rows (#221)', () => {
  it('a grid naming an existing form view is valid', () => {
    expect(validateView(invoiceList, catalog, allViews)).toEqual([]);
  });

  it('a grid without create stays valid (the <entity>.create fallback)', () => {
    expect(validateView(customerList, catalog, allViews)).toEqual([]);
  });

  it('a grid naming an unknown view fails with view.unknown-view at create.view', () => {
    const issues = validateView(withCreate({ view: 'sales.invoice-v2' }), catalog, allViews);
    expect(issues).toContainEqual(expect.objectContaining({ code: 'view.unknown-view', path: 'create.view' }));
    expect(issuesAt(issues, 'create.view')[0]?.message).toContain('sales.invoice-v2');
  });

  it('a grid naming a grid view (not a form) fails with view.not-a-form at create.view', () => {
    const issues = validateView(withCreate({ view: 'customer.list' }), catalog, allViews);
    expect(issues).toContainEqual(expect.objectContaining({ code: 'view.not-a-form', path: 'create.view' }));
    expect(issues.map((i) => i.code)).not.toContain('view.unknown-view');
  });

  it('a grid naming itself is not a form', () => {
    const issues = validateView(withCreate({ view: 'sales.invoice-list' }), catalog, allViews);
    expect(issues).toContainEqual(expect.objectContaining({ code: 'view.not-a-form', path: 'create.view' }));
  });

  it('the named view is looked up among the views given, not assumed: without them it is unknown', () => {
    const issues = validateView(invoiceList, catalog, [invoiceList, customerList]);
    expect(issues).toContainEqual(expect.objectContaining({ code: 'view.unknown-view', path: 'create.view' }));
  });

  it.each([
    ['a string', 'sales.invoice', 'create'],
    ['an array', ['sales.invoice'], 'create'],
    ['an object without view', {}, 'create.view'],
    ['an empty view id', { view: ' ' }, 'create.view'],
    ['a number as view id', { view: 7 }, 'create.view'],
  ])('create as %s is view.invalid-shape', (_name, create, path) => {
    const issues = validateView(withCreate(create), catalog, allViews);
    expect(issues).toContainEqual(expect.objectContaining({ code: 'view.invalid-shape', path }));
  });

  it('only a grid view names a create form: create on a form view is view.invalid-shape', () => {
    const issues = validateView({ ...invoiceForm, create: { view: 'sales.invoice' } }, catalog, allViews);
    expect(issues).toContainEqual(expect.objectContaining({ code: 'view.invalid-shape', path: 'create' }));
  });
});

describe('usableViews: a grid with a broken create is not loaded (#221)', () => {
  beforeEach(() => {
    vi.spyOn(console, 'warn').mockImplementation(() => {});
  });
  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('keeps a grid whose create names a form served alongside it', () => {
    expect(usableViews(allViews, catalog).map((v) => v.id)).toEqual(['sales.invoice', 'sales.invoice-list', 'customer.list']);
  });

  it('drops a grid whose create names a view that is not served', () => {
    const ids = usableViews([invoiceList, customerList], catalog).map((v) => v.id);
    expect(ids).toEqual(['customer.list']);
  });

  it('drops a grid whose create names a grid', () => {
    const broken = { ...invoiceList, create: { view: 'customer.list' } };
    expect(usableViews([invoiceForm, broken, customerList], catalog).map((v) => v.id)).toEqual(['sales.invoice', 'customer.list']);
  });
});

describe('listCreateAction: the button a list shows next to its title (#221)', () => {
  const everything = ['customers.write', 'sales.post'];

  it('Sales invoices offers New sales invoice / Uus müügiarve, opening the designed sales.invoice form', () => {
    expect(listCreateAction(invoiceList, allViews, catalog, everything)).toEqual({
      command: 'sales.post-invoice',
      to: '/views/sales.invoice',
      label: { en: 'New sales invoice', et: 'Uus müügiarve' },
    });
  });

  it('the label is the named form view title, not the command label ("Post sales invoice")', () => {
    const action = listCreateAction(invoiceList, allViews, catalog, everything);
    expect(action?.label.en).not.toBe(salesPostInvoice.label.en);
  });

  it('Customers still offers Create customer through the customer.create command (fallback)', () => {
    expect(listCreateAction(customerList, allViews, catalog, everything)).toEqual({
      command: 'customer.create',
      to: '/commands/customer.create',
      label: { en: 'Create customer', et: 'Loo klient' },
    });
  });

  it('a named form wins over the <entity>.create fallback', () => {
    // A customer list that names a designed form opens that form, not /commands/customer.create.
    const designed: ViewDefinition = { id: 'customer.new', version: 1, kind: 'form', title: { en: 'New customer', et: 'Uus klient' }, command: 'customer.create' };
    const list: ViewDefinition = { ...customerList, create: { view: 'customer.new' } };
    expect(listCreateAction(list, [...allViews, designed], catalog, everything)).toEqual({
      command: 'customer.create',
      to: '/views/customer.new',
      label: { en: 'New customer', et: 'Uus klient' },
    });
  });

  it('no button on Sales invoices without the sales.post scope', () => {
    expect(listCreateAction(invoiceList, allViews, catalog, ['customers.write'])).toBeUndefined();
  });

  it('no button on Customers without the customers.write scope', () => {
    expect(listCreateAction(customerList, allViews, catalog, ['sales.post'])).toBeUndefined();
  });

  it('no button for a user without any scope', () => {
    expect(listCreateAction(invoiceList, allViews, catalog, [])).toBeUndefined();
    expect(listCreateAction(customerList, allViews, catalog, [])).toBeUndefined();
  });

  it('a list whose entity has no create command and names no form has no button', () => {
    const plain: ViewDefinition = { id: 'sales.invoice-list', version: 1, kind: 'grid', title: invoiceList.title, query: 'sales.invoice-list' };
    expect(listCreateAction(plain, allViews, catalog, everything)).toBeUndefined();
  });

  it('a named form whose command is not in the catalog has no button', () => {
    const orphan: ViewDefinition = { ...invoiceForm, command: 'sales.post-invoice-v9' };
    expect(listCreateAction(invoiceList, [orphan, invoiceList, customerList], catalog, everything)).toBeUndefined();
  });
});
