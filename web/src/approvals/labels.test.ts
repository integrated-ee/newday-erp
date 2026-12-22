import { adaptCatalog } from '../api/adapt';
import type { Locale } from '../contracts/types';
import { Contracts } from './labels';

/*
 * Spec docs/specs/approval-review-card.md, decision 7, RVA9 and RVA27 (#116), written with the implementation: what the
 * members of a stored command, an event and a record are called, by the contracts of the metadata as the server writes them.
 */

const labels = (en: string, et?: string) => ({ 'x-labels': et === undefined ? { en } : { en, et } });
const command = (name: string, properties: Record<string, unknown>, more: Record<string, unknown> = {}) => ({
  name,
  module: name.split('.')[0],
  labels: { en: name, et: name },
  fields: [],
  schema: { type: 'object', properties },
  ...more,
});

const catalog = adaptCatalog({
  commands: [
    command('sales.post', { dueDate: labels('Due date', 'Maksetähtaeg'), partyId: { ...labels('Customer', 'Klient'), 'x-reference': 'customer' }, terms: labels('Terms', 'Tingimused') }),
    command('sales.change', { dueDate: labels('Due date', 'Maksetähtaeg'), lines: { type: 'array', items: { type: 'object', properties: { price: labels('Price', 'Hind') } } } }),
    command('purchase.post', { dueDate: labels('Pay by', 'Maksta hiljemalt'), partyId: { ...labels('Vendor', 'Tarnija'), 'x-reference': 'vendor' }, terms: labels('Conditions', 'Tarnetingimused') }),
    command('purchase.change', { terms: labels('Conditions', 'Tarnetingimused') }),
    command('acme.pack', { colour: labels('Colour', 'Värv'), dueDate: {} }, { partner: true }),
  ],
  events: [
    { name: 'sales.posted', module: 'sales', labels: { en: 'Posted' }, schema: { properties: { dueDate: labels('Due date'), terms: labels('Agreed terms'), partyId: {}, price: {}, colour: {}, madeUp: {} } } },
    { name: 'stock.moved', module: 'stock', labels: { en: 'Moved' }, schema: { properties: { terms: labels('Agreed terms') } } },
    { name: 'acme.packed', module: 'acme', partner: true, labels: { en: 'Packed' }, schema: { properties: { dueDate: {}, colour: labels('Colour') } } },
  ],
  records: [{ entity: 'customer', labels: { en: 'Customer', et: 'Klient' }, titleField: 'name', fields: [] }],
});
const contracts = Contracts.of(catalog);

const called = (event: string, member: string, locale: Locale) => {
  const contract = contracts.event(event);
  return contracts.label(member, contract.schema?.properties?.[member], contract, locale);
};

describe('what a member of an event is called', () => {
  it('has its own label in English', () => {
    expect(called('sales.posted', 'dueDate', 'en')).toBe('Due date');
    expect(called('sales.posted', 'terms', 'en')).toBe('Agreed terms');
  });

  it.each([
    ['of the field that says the same in English', 'sales.posted', 'dueDate', 'Maksetähtaeg'],
    ['else of a field of its own module', 'sales.posted', 'terms', 'Tingimused'],
    ['else of the most usual one', 'stock.moved', 'terms', 'Tarnetingimused'],
    ['also of a field in a line', 'sales.posted', 'price', 'Hind'],
  ])('has the Estonian label %s', (_, event, member, expected) => {
    expect(called(event, member, 'et')).toBe(expected);
  });

  it('keeps its contract name when nothing has a label for it', () => {
    for (const locale of ['en', 'et'] as const) expect(called('sales.posted', 'madeUp', locale)).toBe('madeUp');
  });
});

describe('a partner module\'s words (RVA9)', () => {
  it('are lent to nothing of the product', () => {
    for (const locale of ['en', 'et'] as const) expect(called('sales.posted', 'colour', locale)).toBe('colour');
  });

  it('are not taken from the product either', () => {
    for (const locale of ['en', 'et'] as const) expect(called('acme.packed', 'dueDate', locale)).toBe('dueDate');
    expect(called('acme.packed', 'colour', 'et')).toBe('Colour');
  });
});

it('a member names a record of the kind that its contract, or a like-named field, says, when there is one', () => {
  const of = (event: string) => contracts.reference('partyId', undefined, contracts.event(event));
  // Vendors have no page here: the id is no vendor's then, and is not looked for as one.
  expect(of('sales.posted')).toBe('customer');
  expect(of('acme.packed')).toBeUndefined();
  expect(contracts.reference('partyId', { 'x-reference': 'vendor' }, contracts.event('sales.posted'))).toBeUndefined();
});

it('the metadata of the product says which module brought what (RVA9)', () => {
  expect(contracts.command('acme.pack')).toMatchObject({ own: false, module: 'acme', nullKeeps: false });
  expect(contracts.event('acme.packed')).toMatchObject({ own: false, module: 'acme' });
  expect(contracts.command('sales.post')).toMatchObject({ own: true, nullKeeps: true });
  // What the catalogue does not know, such as a command of a module that is gone, is nobody's.
  expect(contracts.command('gone.pack')).toMatchObject({ own: false, module: undefined, schema: undefined });
});
