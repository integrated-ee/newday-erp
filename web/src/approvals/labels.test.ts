import { adaptCatalog } from '../api/adapt';
import type { ContractSchema, Locale } from '../contracts/types';
import { realCatalog } from '../test/vatReturnPages';
import { Contracts, type Contract } from './labels';

/*
 * Spec docs/specs/approval-review-card.md, decision 7, RVA9 and RVA40 (#116), written with the implementation: what the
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
    command('sales.post', { dueDate: labels('Due date', 'Maksetähtaeg'), partyId: { ...labels('Customer', 'Klient'), 'x-reference': 'customer' }, terms: labels('Terms', 'Tingimused'), no: labels('Document no.', 'Dokumendi nr') }),
    command('sales.change', { dueDate: labels('Due date', 'Maksetähtaeg'), lines: { type: 'array', items: { type: 'object', properties: { price: labels('Price', 'Hind') } } } }),
    command('purchase.post', { dueDate: labels('Pay by', 'Maksta hiljemalt'), partyId: { ...labels('Vendor', 'Tarnija'), 'x-reference': 'vendor' }, terms: labels('Terms', 'Tarnetingimused'), rate: labels('Rate', 'Kurss'), unit: labels('Unit', 'Ühik') }),
    command('purchase.change', { terms: labels('Terms', 'Tarnetingimused'), rate: labels('Rate', 'Määr'), unit: labels('Unit', 'Ühik') }),
    command('acme.pack', { colour: labels('Colour', 'Värv'), dueDate: {} }, { partner: true }),
  ],
  events: [
    {
      name: 'sales.posted',
      module: 'sales',
      labels: { en: 'Posted' },
      schema: { properties: { dueDate: labels('Due date'), terms: labels('Terms'), partyId: labels('Customer id'), no: labels('Document No'), price: labels('Price'), colour: labels('Colour'), bare: {}, madeUp: labels('Made up') } },
    },
    { name: 'stock.moved', module: 'stock', labels: { en: 'Moved' }, schema: { properties: { terms: labels('Terms'), dueDate: labels('Date due'), partyId: labels('Vendor'), unit: labels('Unit') } } },
    { name: 'purchase.posted', module: 'purchase', labels: { en: 'Bought' }, schema: { properties: { rate: labels('Rate'), terms: labels('Terms') } } },
    { name: 'acme.packed', module: 'acme', partner: true, labels: { en: 'Packed' }, schema: { properties: { dueDate: labels('Due date'), colour: labels('Colour') } } },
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
    expect(called('stock.moved', 'dueDate', 'en')).toBe('Date due');
  });

  it.each([
    ['that says the same in English', 'sales.posted', 'dueDate', 'Maksetähtaeg'],
    ['that says the same but for a capital and a full stop', 'sales.posted', 'no', 'Dokumendi nr'],
    ['that says the same but for "id"', 'sales.posted', 'partyId', 'Klient'],
    ['in a line', 'sales.posted', 'price', 'Hind'],
    ['of its own module, when that has one word for it, whatever the others say', 'sales.posted', 'terms', 'Tingimused'],
    ['of its own module, when that has one word for it, more than once', 'purchase.posted', 'terms', 'Tarnetingimused'],
    ['of other modules, when its own has none and they have one word for it', 'stock.moved', 'unit', 'Ühik'],
    ['of another module, when only that one says the same', 'stock.moved', 'partyId', 'Tarnija'],
  ])('has the Estonian label of the field of its name %s', (_, event, member, expected) => {
    expect(called(event, member, 'et')).toBe(expected);
  });

  it.each([
    ['the fields of its name say something else', 'stock.moved', 'dueDate', 'Date due'],
    ['no field has its name', 'sales.posted', 'madeUp', 'Made up'],
    ['the other modules have two words for it', 'stock.moved', 'terms', 'Terms'],
    ['its own module has two words for it', 'purchase.posted', 'rate', 'Rate'],
  ])('is called in English when %s', (_, event, member, expected) => {
    expect(called(event, member, 'et')).toBe(expected);
  });

  it('the product: a rate of tax is never called an exchange rate', () => {
    const product = Contracts.of(realCatalog);
    const rates: string[] = [];
    const visit = (at: string, { properties = {} }: ContractSchema, contract: Contract) => {
      for (const [name, member] of Object.entries(properties)) {
        if (/^rates?$/.test(name)) rates.push(`${at}${name}: ${product.label(name, member, contract, 'et')}`);
        visit(`${at}${name}.`, member, contract);
        visit(`${at}${name}.`, member.items ?? {}, contract);
      }
    };
    for (const { name } of realCatalog.events ?? []) visit(`${name}:`, product.event(name).schema ?? {}, product.event(name));
    expect(rates.filter((rate) => /tax|vat/i.test(rate)).length).toBeGreaterThan(10);
    expect(rates.filter((rate) => /tax|vat/i.test(rate) && /kurs/i.test(rate))).toEqual([]);
    expect(rates).toContain('currency.exchange-rate-set:rate: Kurss');
  });

  it('keeps its contract name when it has no label at all', () => {
    for (const locale of ['en', 'et'] as const) expect(called('sales.posted', 'bare', locale)).toBe('bare');
  });
});

describe('a partner module\'s words (RVA9)', () => {
  it('are lent to nothing of the product', () => {
    expect(called('sales.posted', 'colour', 'et')).toBe('Colour');
  });

  it('are not taken from the product either', () => {
    expect(called('acme.packed', 'dueDate', 'et')).toBe('Due date');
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
  expect(contracts.command('acme.pack')).toMatchObject({ own: false, module: 'acme', command: true });
  expect(contracts.event('acme.packed')).toMatchObject({ own: false, module: 'acme', command: false });
  expect(contracts.command('sales.post')).toMatchObject({ own: true, command: true });
  // What the catalogue does not know, such as a command of a module that is gone, is nobody's.
  expect(contracts.command('gone.pack')).toMatchObject({ own: false, module: undefined, schema: undefined });
});
