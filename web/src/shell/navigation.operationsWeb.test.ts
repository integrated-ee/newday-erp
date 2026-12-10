import type { QueryMeta } from '../contracts/types';
import type { ViewDefinition, ViewNavSection } from '../views/viewDefinition';
import { listViewForEntity, navigationSections } from './navigation';

// docs/specs/operations-web.md (#504) section 1 on the web's navigation functions: the two new sections between
// Purchases and Finance (OW2, OW3), entries hidden by scope and a section left empty dropped (OW4), and the list a record
// belongs to picked in navigation order among the views the person may see, else the first in navigation order
// regardless (OW6, OW6a; ui-polish U54 amended). The views are registered in a scrambled order on purpose.
//
// Proposed signature (SIGNATURES.md): listViewForEntity(entity, views, queries, scopes?: readonly string[]).

const pick = listViewForEntity as (entity: string, views: readonly ViewDefinition[], queries: readonly QueryMeta[], scopes?: readonly string[]) => ViewDefinition | null;

const S = (id: string, en: string, et: string, order: number): ViewNavSection => ({ id, title: { en, et }, order });
const SALES = S('sales', 'Sales', 'Müük', 10);
const PURCHASES = S('purchases', 'Purchases', 'Ost', 20);
const INVENTORY = S('inventory', 'Inventory', 'Ladu', 25);
const MANUFACTURING = S('manufacturing', 'Manufacturing', 'Tootmine', 27);
const FINANCE = S('finance', 'Finance', 'Finants', 30);

function grid(id: string, en: string, section: ViewNavSection, navOrder: number, scope?: string): ViewDefinition {
  return { id, version: 1, kind: 'grid', title: { en, et: en }, query: id, section, navOrder, ...(scope ? { scope } : {}) };
}

const VIEWS: ViewDefinition[] = [
  grid('overhead-rule.list', 'Overhead rules', MANUFACTURING, 80, 'manufacturing.setup'),
  grid('stock.on-hand', 'Stock on hand', INVENTORY, 40),
  grid('account.list', 'Chart of accounts', FINANCE, 10),
  grid('bom.where-used', 'Where used', MANUFACTURING, 60, 'manufacturing.setup'),
  grid('order-posting-setup.list', 'Order posting setup', INVENTORY, 90, 'inventory.setup'),
  grid('stock.position', 'Stock value', INVENTORY, 50),
  grid('cost-version.list', 'Cost versions', INVENTORY, 70, 'standard-cost.manage'),
  grid('purchase.return-list', 'Returns to vendors', PURCHASES, 35),
  grid('bom.list', 'BOMs', MANUFACTURING, 40, 'manufacturing.setup'),
  grid('item.list', 'Items', INVENTORY, 10),
  grid('sales.order-list', 'Sales orders', SALES, 25),
  grid('standard-cost.list', 'Standard costs', INVENTORY, 75, 'standard-cost.manage'),
  grid('work-center.list', 'Work centers', MANUFACTURING, 70, 'manufacturing.setup'),
  grid('routing.list', 'Routings', MANUFACTURING, 50, 'manufacturing.setup'),
  grid('inventory-posting-setup.list', 'Inventory posting setup', INVENTORY, 80, 'inventory.setup'),
  grid('location.list', 'Locations', INVENTORY, 20),
  grid('stock.ledger', 'Stock ledger', INVENTORY, 60),
  grid('stock.document-list', 'Stock documents', INVENTORY, 30),
  grid('sales.shipment-list', 'Shipments', SALES, 27),
];

const ADMIN = ['inventory.setup', 'manufacturing.setup', 'standard-cost.manage'];
const ACCOUNTANT = ['reporting.read', 'sales.post'];

const q = (name: string, entity: string): QueryMeta => ({ name, label: { en: name, et: name }, entity, columns: [] });
const QUERIES: QueryMeta[] = [
  q('item.list', 'item'),
  q('stock.on-hand', 'item'),
  q('stock.position', 'item'),
  q('cost-version.list', 'cost-version'),
  q('standard-cost.list', 'standard-cost'),
  q('bom.list', 'bom'),
  q('bom.where-used', 'bom'),
  q('sales.order-list', 'sales-order'),
  q('purchase.return-list', 'purchase-return'),
  q('stock.ledger', 'stock-document'),
  q('stock.document-list', 'stock-document'),
];

describe('OW2, OW3 the Inventory and Manufacturing sections', () => {
  it('sit between Purchases and Finance, each in navOrder', () => {
    const sections = navigationSections(VIEWS, ADMIN);

    expect(sections.map((s) => s.id)).toEqual(['sales', 'purchases', 'inventory', 'manufacturing', 'finance']);
    expect(sections.find((s) => s.id === 'inventory')!.title).toEqual({ en: 'Inventory', et: 'Ladu' });
    expect(sections.find((s) => s.id === 'manufacturing')!.title).toEqual({ en: 'Manufacturing', et: 'Tootmine' });
    expect(sections.find((s) => s.id === 'inventory')!.views.map((v) => v.title.en)).toEqual([
      'Items', 'Locations', 'Stock documents', 'Stock on hand', 'Stock value', 'Stock ledger', 'Cost versions', 'Standard costs', 'Inventory posting setup', 'Order posting setup',
    ]);
    expect(sections.find((s) => s.id === 'manufacturing')!.views.map((v) => v.title.en)).toEqual(['BOMs', 'Routings', 'Where used', 'Work centers', 'Overhead rules']);
    expect(sections.find((s) => s.id === 'sales')!.views.map((v) => v.id)).toEqual(['sales.order-list', 'sales.shipment-list']);
  });
});

describe('OW4 the accountant', () => {
  it('sees Inventory without cost versions, standard costs and the posting setups, and no Manufacturing', () => {
    const sections = navigationSections(VIEWS, ACCOUNTANT);

    expect(sections.map((s) => s.id)).toEqual(['sales', 'purchases', 'inventory', 'finance']);
    expect(sections.find((s) => s.id === 'inventory')!.views.map((v) => v.title.en)).toEqual(['Items', 'Locations', 'Stock documents', 'Stock on hand', 'Stock value', 'Stock ledger']);
  });
});

describe('OW6, OW6a the list of a record: navigation order, not registration order', () => {
  it('item opens under Items, though Stock on hand and Stock value were registered first', () => {
    expect(pick('item', VIEWS, QUERIES, ADMIN)?.id).toBe('item.list');
    expect(pick('item', VIEWS, QUERIES, ACCOUNTANT)?.id).toBe('item.list');
  });

  it('bom opens under BOMs, not Where used; a stock document under Stock documents, not the ledger', () => {
    expect(pick('bom', VIEWS, QUERIES, ADMIN)?.id).toBe('bom.list');
    expect(pick('stock-document', VIEWS, QUERIES, ADMIN)?.id).toBe('stock.document-list');
  });

  it('the order documents and returns open under their lists', () => {
    expect(pick('sales-order', VIEWS, QUERIES, ADMIN)?.id).toBe('sales.order-list');
    expect(pick('purchase-return', VIEWS, QUERIES, ADMIN)?.id).toBe('purchase.return-list');
    expect(pick('standard-cost', VIEWS, QUERIES, ADMIN)?.id).toBe('standard-cost.list');
  });

  it('OW6a: the only list of the entity, hidden from the accountant, is still the breadcrumb', () => {
    expect(pick('cost-version', VIEWS, QUERIES, ACCOUNTANT)?.id).toBe('cost-version.list');
    expect(pick('bom', VIEWS, QUERIES, ACCOUNTANT)?.id).toBe('bom.list');
  });

  it('a list the person may see wins over an earlier one hidden from her', () => {
    const hiddenFirst = grid('item.secret-list', 'Secret items', SALES, 5, 'secret.read');
    const views = [...VIEWS, hiddenFirst];
    const queries = [...QUERIES, q('item.secret-list', 'item')];

    expect(pick('item', views, queries, ACCOUNTANT)?.id).toBe('item.list');
    expect(pick('item', views, queries, ['secret.read'])?.id).toBe('item.secret-list');
  });

  it('section order decides before navOrder', () => {
    const late = grid('late.items', 'Late', FINANCE, 1);
    const early = grid('early.items', 'Early', PURCHASES, 99);
    const queries = [q('late.items', 'thing'), q('early.items', 'thing')];

    expect(pick('thing', [late, early], queries, [])?.id).toBe('early.items');
    expect(pick('thing', [early, late], queries, [])?.id).toBe('early.items');
  });
});
