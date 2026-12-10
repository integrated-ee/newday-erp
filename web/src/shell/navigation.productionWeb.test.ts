import type { QueryMeta } from '../contracts/types';
import type { ViewDefinition, ViewNavSection } from '../views/viewDefinition';
import { listViewForEntity, navigationSections } from './navigation';

// docs/specs/production-web.md (#517) PW2 to PW5 on the web's navigation functions, with the views as PW1 ships them
// (section, navOrder, scope; the contract test ProductionWebContractTests proves the server ships exactly these). The
// views are registered in a scrambled order on purpose. Amends operations-web OW3 and OW4.

const pick = listViewForEntity as (entity: string, views: readonly ViewDefinition[], queries: readonly QueryMeta[], scopes?: readonly string[]) => ViewDefinition | null;

const MANUFACTURING: ViewNavSection = { id: 'manufacturing', title: { en: 'Manufacturing', et: 'Tootmine' }, order: 27 };

function grid(id: string, en: string, et: string, navOrder: number, scope?: string): ViewDefinition {
  return { id, version: 1, kind: 'grid', title: { en, et }, query: id, section: MANUFACTURING, navOrder, ...(scope ? { scope } : {}) };
}

const VIEWS: ViewDefinition[] = [
  grid('overhead-rule.list', 'Overhead rules', 'Üldkulu reeglid', 80, 'manufacturing.setup'),
  grid('production.absorption', 'Absorption', 'Kapitaliseerimine', 35),
  grid('bom.list', 'BOMs', 'Kooslused', 40, 'manufacturing.setup'),
  grid('production.wip-reconciliation', 'WIP reconciliation', 'Lõpetamata toodangu võrdlus', 32, 'cost.adjust'),
  grid('production.posting-list', 'Production postings', 'Tootmiskanded', 20),
  grid('work-center.list', 'Work centers', 'Töökeskused', 70, 'manufacturing.setup'),
  grid('production.order-list', 'Production orders', 'Tootmistellimused', 10),
  grid('routing.list', 'Routings', 'Marsruudid', 50, 'manufacturing.setup'),
  grid('production.wip', 'Work in progress', 'Lõpetamata toodang', 30),
  grid('bom.where-used', 'Where used', 'Kasutuskohad', 60, 'manufacturing.setup'),
];

const ADMIN = ['manufacturing.setup', 'cost.adjust', 'production.order', 'production.post', 'production.close'];
const ACCOUNTANT = ['reporting.read', 'cost.adjust'];
const SHOP_FLOOR = ['production.post'];

const titles = (scopes: readonly string[], locale: 'en' | 'et' = 'en') =>
  navigationSections(VIEWS, scopes)
    .find((s) => s.id === 'manufacturing')
    ?.views.map((v) => v.title[locale]);

const PRODUCTION = ['Production orders', 'Production postings', 'Work in progress', 'WIP reconciliation', 'Absorption'];

it('PW2: the admin sees the production entries first, then the M1 entries', () => {
  expect(titles(ADMIN)).toEqual([...PRODUCTION, 'BOMs', 'Routings', 'Where used', 'Work centers', 'Overhead rules']);
});

it('PW3: the accountant gets a Manufacturing heading with the five production entries and no M1 entry', () => {
  expect(titles(ACCOUNTANT)).toEqual(PRODUCTION);
});

it('PW3: the shop-floor person sees the same without WIP reconciliation', () => {
  expect(titles(SHOP_FLOOR)).toEqual(['Production orders', 'Production postings', 'Work in progress', 'Absorption']);
});

it('PW4: the Estonian section', () => {
  expect(titles(ADMIN, 'et')).toEqual([
    'Tootmistellimused', 'Tootmiskanded', 'Lõpetamata toodang', 'Lõpetamata toodangu võrdlus', 'Kapitaliseerimine',
    'Kooslused', 'Marsruudid', 'Kasutuskohad', 'Töökeskused', 'Üldkulu reeglid',
  ]);
});

describe('PW5: the list of a production record (U54)', () => {
  const q = (name: string, entity: string): QueryMeta => ({ name, label: { en: name, et: name }, entity, columns: [] });
  // production.wip lists production orders too (openField no), after Production orders in navigation order.
  const queries = [q('production.wip', 'production-order'), q('production.order-list', 'production-order'), q('production.posting-list', 'production-posting')];

  it('MO-1 is under Production orders, not Work in progress; MP-1 under Production postings', () => {
    expect(pick('production-order', VIEWS, queries, ADMIN)?.id).toBe('production.order-list');
    expect(pick('production-order', VIEWS, queries, SHOP_FLOOR)?.id).toBe('production.order-list');
    expect(pick('production-posting', VIEWS, queries, ACCOUNTANT)?.id).toBe('production.posting-list');
  });

  it('a stock lot has no list breadcrumb (no grid view lists stock-lot)', () => {
    expect(pick('stock-lot', VIEWS, [...queries, q('stock.lots', 'stock-lot')], ADMIN)).toBeNull();
  });
});
