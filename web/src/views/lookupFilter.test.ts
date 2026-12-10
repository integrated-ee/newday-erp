import { resolveLookupFilter } from './lookupFilter';

// Spec ui-polish U37, U38 (#267): the Applies to picker of a payment asks the open-item lookup with the payment's party.

describe('resolveLookupFilter (U37, U38)', () => {
  it('no hint: no filters', () => {
    expect(resolveLookupFilter(undefined, { customerId: { id: 'cust-1', label: 'Acme OÜ' } })).toEqual({ filters: undefined });
    expect(resolveLookupFilter({}, {})).toEqual({ filters: undefined });
  });

  it('$field takes the picked option\'s id, never its label', () => {
    expect(resolveLookupFilter({ partyId: '$customerId' }, { customerId: { id: 'cust-1', label: 'Acme OÜ' } })).toEqual({ filters: { partyId: 'cust-1' } });
  });

  it('$field takes a text value as it is, a number as text', () => {
    expect(resolveLookupFilter({ partyOf: '$paymentNo' }, { paymentNo: 'PR-1' })).toEqual({ filters: { partyOf: 'PR-1' } });
    expect(resolveLookupFilter({ year: '$fiscalYear' }, { fiscalYear: 2026 })).toEqual({ filters: { year: '2026' } });
  });

  it('a literal is sent as written', () => {
    expect(resolveLookupFilter({ status: 'posted', partyId: '$customerId' }, { customerId: 'cust-2' })).toEqual({ filters: { status: 'posted', partyId: 'cust-2' } });
  });

  it.each([
    ['missing', {}],
    ['null', { customerId: null }],
    ['blank text', { customerId: '  ' }],
    ['an option without an id', { customerId: { id: '', label: '' } }],
  ])('U38: an empty $field (%s) names the field to fill in first', (_case, values) => {
    expect(resolveLookupFilter({ partyId: '$customerId' }, values as Record<string, unknown>)).toEqual({ missing: 'customerId' });
  });

  it('the first empty field in the filter\'s order is named', () => {
    expect(resolveLookupFilter({ partyId: '$customerId', currency: '$currency' }, { currency: '' })).toEqual({ missing: 'customerId' });
    expect(resolveLookupFilter({ partyId: '$customerId', currency: '$currency' }, { customerId: 'c', currency: '' })).toEqual({ missing: 'currency' });
  });
});
