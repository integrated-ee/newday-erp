import type { CommandMeta, ContractCatalog, QueryMeta } from '../contracts/types';
import { contractCatalog } from '../test/fixtures';
import { listCreateAction } from './listCreate';
import type { ViewCreate, ViewDefinition } from './viewDefinition';
import { validateView } from './viewDefinition';

// docs/specs/operations-web.md (#504) "create: false" (OW7, OW8): a grid view's `create` may be `false`, and then the list
// offers no New whatever its entity's commands; validateView accepts `false` or `{ view }` and refuses `true`
// (`view.invalid-shape` at `create`). The lists with a form view show New under the form's title, the entity rule lists
// under the create command's label.
//
// Proposed type (SIGNATURES.md): ViewDefinition.create?: ViewCreate | false. Until then `false` is cast.

const NO_CREATE = false as unknown as ViewCreate;
const TRUE_CREATE = true as unknown as ViewCreate;

const command = (name: string, en: string, scopes?: string[]): CommandMeta => ({
  ...contractCatalog.commands[0]!,
  name,
  label: { en, et: en },
  fields: [],
  ...(scopes ? { scopes } : {}),
});

const itemCreate = command('item.create', 'Create item', ['inventory.write']);
const stockReceipt = command('stock.post-receipt', 'Post stock receipt', ['inventory.post']);
const query = (name: string, entity: string): QueryMeta => ({
  name,
  label: { en: name, et: name },
  entity,
  columns: [{ name: 'itemNo', type: 'text', required: true, label: { en: 'Item', et: 'Kaup' } }],
});

const catalog: ContractCatalog = {
  ...contractCatalog,
  commands: [itemCreate, stockReceipt],
  queries: [query('stock.on-hand', 'item'), query('stock.position', 'item'), query('item.list', 'item'), query('stock.document-list', 'stock-document')],
};

const receiptForm: ViewDefinition = { id: 'stock.receipt', version: 1, kind: 'form', title: { en: 'New stock receipt', et: 'Uus lao vastuvõtt' }, command: 'stock.post-receipt' };
const grid = (id: string, extra: Partial<ViewDefinition> = {}): ViewDefinition => ({ id, version: 1, kind: 'grid', title: { en: id, et: id }, query: id, ...extra });

const onHand = grid('stock.on-hand', { create: NO_CREATE });
const position = grid('stock.position', { create: NO_CREATE });
const items = grid('item.list');
const documents = grid('stock.document-list', { create: { view: 'stock.receipt' } });
const VIEWS = [onHand, position, items, documents, receiptForm];
const ALL = ['inventory.write', 'inventory.post'];

describe('OW8 the New button of each list', () => {
  it('create: false offers none, though item.create exists and the user may run it', () => {
    expect(listCreateAction(onHand, VIEWS, catalog, ALL)).toBeUndefined();
    expect(listCreateAction(position, VIEWS, catalog, ALL, () => true)).toBeUndefined();
  });

  it('the entity rule: Items offers item.create under its label', () => {
    expect(listCreateAction(items, VIEWS, catalog, ALL)).toEqual({ command: 'item.create', to: '/commands/item.create', label: { en: 'Create item', et: 'Create item' } });
  });

  it('a form view: Stock documents offers New stock receipt', () => {
    expect(listCreateAction(documents, VIEWS, catalog, ALL)).toEqual({ command: 'stock.post-receipt', to: '/views/stock.receipt', label: { en: 'New stock receipt', et: 'Uus lao vastuvõtt' } });
  });

  it('the accountant sees New only where she may run the command', () => {
    expect(listCreateAction(documents, VIEWS, catalog, ['inventory.write'])).toBeUndefined();
    expect(listCreateAction(items, VIEWS, catalog, ['inventory.write'])?.command).toBe('item.create');
    expect(listCreateAction(documents, VIEWS, catalog, [], (name) => name === 'stock.post-receipt')?.command).toBe('stock.post-receipt');
  });
});

describe('OW7 validateView takes create: false or a form view, never true', () => {
  it('create: false is no issue', () => {
    expect(validateView(onHand, catalog, VIEWS)).toEqual([]);
  });

  it('create: { view } naming a form is no issue', () => {
    expect(validateView(documents, catalog, VIEWS)).toEqual([]);
  });

  it('create: true is view.invalid-shape at create', () => {
    const issues = validateView(grid('stock.on-hand', { create: TRUE_CREATE }), catalog, VIEWS);

    expect(issues).toEqual([expect.objectContaining({ code: 'view.invalid-shape', path: 'create' })]);
  });

  it.each([['yes'], [1], [null]])('create: %p is view.invalid-shape at create', (value) => {
    const issues = validateView({ ...grid('stock.on-hand'), create: value }, catalog, VIEWS);

    expect(issues.map((i) => [i.code, i.path])).toContainEqual(['view.invalid-shape', 'create']);
  });
});
