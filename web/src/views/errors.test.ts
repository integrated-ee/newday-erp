import type { TypedError } from '../contracts/types';
import { customerCreate, fieldOf, salesPostInvoice } from '../test/fixtures';
import { mapErrorsToFields, normalizeFieldPath } from './errors';
import type { FormLayout, LayoutItem } from './layout';

// Spec U7: any refusal shows the typed error on the field it is about, with its suggested next
// step. The server writes paths the C# way (PascalCase, JSON-path style); the form keys inputs by
// camelCase payload paths. Mapping must place every error somewhere - an error that silently
// disappears leaves the person staring at a form that "does nothing".

describe('normalizeFieldPath', () => {
  it.each([
    ['Name', 'name'],
    ['name', 'name'],
    ['PostingDate', 'postingDate'],
    ['$.Lines[1].Quantity', 'lines[1].quantity'],
    ['$.lines[0].unitPrice', 'lines[0].unitPrice'],
    ['Lines[0].UnitPrice', 'lines[0].unitPrice'],
    ['lines.1.quantity', 'lines[1].quantity'],
    ['/lines/1/quantity', 'lines[1].quantity'],
    ['/Lines/12/UnitPrice', 'lines[12].unitPrice'],
    ['lines[1].quantity', 'lines[1].quantity'],
  ])('%s -> %s', (input, expected) => {
    expect(normalizeFieldPath(input)).toBe(expected);
  });
});

function itemFor(command: typeof customerCreate, name: string): LayoutItem {
  const field = fieldOf(command, name);
  return { field, path: name, widget: field.type === 'lines' ? 'grid' : 'text', label: field.label, span: 1 };
}

// Built by hand, not with layoutForm, so these tests only depend on the error mapping.
const customerLayout: FormLayout = {
  command: customerCreate,
  sections: [
    {
      id: 'main',
      columns: 2,
      collapsed: false,
      items: ['name', 'registrationNumber', 'postingGroup'].map((n) => itemFor(customerCreate, n)),
    },
    { id: 'tax', columns: 2, collapsed: false, items: [itemFor(customerCreate, 'vatNumber')] },
  ],
};

const invoiceLayout: FormLayout = {
  command: salesPostInvoice,
  sections: [
    {
      id: 'main',
      columns: 2,
      collapsed: false,
      items: ['customerId', 'postingDate', 'currency', 'lines'].map((n) => itemFor(salesPostInvoice, n)),
    },
  ],
};

const err = (code: string, field: string | null | undefined, message = code): TypedError => ({
  code,
  message,
  field,
  rule: null,
  suggestion: null,
});

function placedCount(map: ReturnType<typeof mapErrorsToFields>): number {
  return Object.values(map.byPath).reduce((sum, list) => sum + list.length, 0);
}

describe('mapErrorsToFields', () => {
  it('puts an error on a top-level field under its normalized path', () => {
    const e = err('customer.name-required', 'Name', 'Name is required.');
    const map = mapErrorsToFields([e], customerLayout);
    expect(map.byPath).toEqual({ name: [e] });
    expect(map.unplaced).toEqual([]);
  });

  it('puts a field in a grouped section on its path too', () => {
    const e = err('customer.vat-invalid', 'vatNumber');
    const map = mapErrorsToFields([e], customerLayout);
    expect(map.byPath['vatNumber']).toEqual([e]);
  });

  it('puts a line error under the line path when the lines field is on the form', () => {
    // The person must see which line and which column is wrong, not just "lines".
    const e = err('sales.quantity-positive', '$.Lines[1].Quantity', 'Quantity must be positive.');
    const map = mapErrorsToFields([e], invoiceLayout);
    expect(map.byPath['lines[1].quantity']).toEqual([e]);
    expect(map.unplaced).toEqual([]);
  });

  it('an error about the whole lines field goes on "lines"', () => {
    const e = err('sales.lines-required', 'lines');
    const map = mapErrorsToFields([e], invoiceLayout);
    expect(map.byPath['lines']).toEqual([e]);
  });

  it.each<[string, string | null | undefined]>([
    ['null field', null],
    ['undefined field', undefined],
    ['empty field', ''],
    ['a field not on the form', 'foo'],
    ['the hidden commandId', 'commandId'],
    ['an optional field the view left out', 'notes'],
  ])('%s goes to unplaced', (_name, field) => {
    const e = err('x.refused', field);
    const map = mapErrorsToFields([e], customerLayout);
    expect(map.unplaced).toEqual([e]);
    expect(placedCount(map)).toBe(0);
  });

  it('a line path is unplaced when the form has no lines field', () => {
    const e = err('x', 'lines[0].quantity');
    const map = mapErrorsToFields([e], customerLayout);
    expect(map.unplaced).toEqual([e]);
  });

  it('keeps several errors for one field, in order', () => {
    const first = err('customer.name-required', 'name', 'Name is required.');
    const second = err('customer.name-too-long', 'Name', 'Name is too long.');
    const map = mapErrorsToFields([first, second], customerLayout);
    expect(map.byPath['name']).toEqual([first, second]);
  });

  it('loses and duplicates nothing: placed + unplaced = input', () => {
    const errors = [
      err('a', 'name'),
      err('b', null),
      err('c', 'Name'),
      err('d', 'foo'),
      err('e', 'registrationNumber'),
      err('f', undefined),
      err('g', 'PostingGroup'),
    ];
    const map = mapErrorsToFields(errors, customerLayout);
    const placed = Object.values(map.byPath).flat();
    expect(placed.length + map.unplaced.length).toBe(errors.length);
    expect(new Set([...placed, ...map.unplaced])).toEqual(new Set(errors));
    expect(map.unplaced.map((e) => e.code)).toEqual(['b', 'd', 'f']);
    expect(map.byPath['postingGroup']!.map((e) => e.code)).toEqual(['g']);
  });

  it('returns an empty map for no errors', () => {
    expect(mapErrorsToFields([], customerLayout)).toEqual({ byPath: {}, unplaced: [] });
  });
});
