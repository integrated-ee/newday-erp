import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { Locale, TypedError } from '../contracts/types';
import { localizeError } from './serverText';

// docs/specs/price-rules.md (#549), review M1 of #572: the two unit-price refusals rendered through the real generated
// catalogue (contracts/ui-metadata.json) as the web shows them. With arg `rule` the text names the price rule, in en and
// et (Labels; erratum PRE2 for the sales text). Without `rule` the purchase text is exactly today's (main's catalogue
// before #549), and the sales text is PRE2's short form. The server's own message is a sentinel, so a test passes only
// when the catalogue's template was used.

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));
const messages = catalog.messages ?? null;

const SENTINEL = 'server message (not shown when the catalogue has the code)';

function refusal(code: string, args: Record<string, string>): TypedError {
  return { code, message: SENTINEL, field: 'lines[0].unitPrice', rule: 'order-unit-price-given', args, suggestion: null } as TypedError;
}

const show = (error: TypedError, locale: Locale) => localizeError(error, messages, locale).message;

describe('the unit-price refusals in the catalogue', () => {
  it.each(['purchase.unit-price-required', 'sales.order-unit-price-required'])('%s has a catalogue entry in en and et', (code) => {
    const entry = messages?.errors[code];
    expect(entry, `the catalogue must have ${code}`).toBeDefined();
    expect(entry?.message.en?.trim()).toBeTruthy();
    expect(entry?.message.et?.trim()).toBeTruthy();
  });
});

describe('with arg rule the text names the price rule (review M1)', () => {
  it('purchase.unit-price-required in English', () => {
    const text = show(refusal('purchase.unit-price-required', { item: 'WIDGET', location: 'SHOP', rule: 'toy.markup' }), 'en');
    expect(text).not.toBe(SENTINEL);
    expect(text).toContain('the price rule toy.markup gave none');
    expect(text).toContain('WIDGET');
    expect(text).not.toMatch(/[[\]{}]/);
  });

  it('purchase.unit-price-required in Estonian', () => {
    const text = show(refusal('purchase.unit-price-required', { item: 'WIDGET', location: 'SHOP', rule: 'toy.markup' }), 'et');
    expect(text).not.toBe(SENTINEL);
    expect(text).toMatch(/hinnareegel toy\.markup ei andnud/);
    expect(text).toContain('WIDGET');
    expect(text).not.toMatch(/[[\]{}]/);
  });

  it('sales.order-unit-price-required in English is PRE2\'s text', () => {
    const text = show(refusal('sales.order-unit-price-required', { item: 'WIDGET', rule: 'toy.list-price' }), 'en');
    expect(text).toBe('Give a unit price for WIDGET: the price rule toy.list-price gave none.');
  });

  it('sales.order-unit-price-required in Estonian is PRE2\'s text', () => {
    const text = show(refusal('sales.order-unit-price-required', { item: 'WIDGET', rule: 'toy.list-price' }), 'et');
    expect(text).toBe('Sisesta ühiku hind kaubale WIDGET: hinnareegel toy.list-price ei andnud hinda.');
  });
});

describe('without arg rule', () => {
  it('purchase.unit-price-required is exactly today\'s text in English', () => {
    expect(show(refusal('purchase.unit-price-required', { item: 'WIDGET', location: 'SHOP' }), 'en')).toBe(
      'Give a unit price: WIDGET has no stock at SHOP to take the cost from.',
    );
  });

  it('purchase.unit-price-required is exactly today\'s text in Estonian', () => {
    expect(show(refusal('purchase.unit-price-required', { item: 'WIDGET', location: 'SHOP' }), 'et')).toBe(
      'Sisesta ühiku hind: kaubal WIDGET pole laos SHOP varu, mille hinda kasutada.',
    );
  });

  it('sales.order-unit-price-required is PRE2\'s short form and names no rule', () => {
    expect(show(refusal('sales.order-unit-price-required', { item: 'WIDGET' }), 'en')).toBe('Give a unit price for WIDGET.');
    expect(show(refusal('sales.order-unit-price-required', { item: 'WIDGET' }), 'et')).toBe('Sisesta ühiku hind kaubale WIDGET.');
  });
});
