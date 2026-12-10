import type { FieldMeta, RecordMeta } from '../contracts/types';
import { customerMeta, customerRecord, customerUpdate, invoiceMeta, invoiceRecord, salesPostCreditMemo } from '../test/recordFixtures';
import { actionsFor, explainTargetFor, fieldLabel, formatFieldValue, prefillFor, recordForStreams, recordTitle } from './recordModel';

// Pure helpers of the record engine (#118). They hold no business rules: every answer comes from the
// metadata and the values. Getting them wrong shows the wrong record, offers "Credit" on an invoice
// that is already credited, or explains the wrong number.

const NBSP = ' '; // Estonian groups digits with a no-break space
const words = { yes: 'Yes', no: 'No' };
const field = (meta: RecordMeta, name: string): FieldMeta => {
  const f = meta.fields.find((x) => x.name === name);
  if (!f) throw new Error(`fixture has no field ${name}`);
  return f;
};

describe('recordTitle', () => {
  it('is the value of the title field', () => {
    expect(recordTitle(customerMeta, customerRecord)).toBe('Põhja Puit OÜ');
    expect(recordTitle(invoiceMeta, invoiceRecord)).toBe('SI-1');
  });

  it('is "" when the title field has no value', () => {
    expect(recordTitle(customerMeta, { ...customerRecord, values: {} })).toBe('');
    expect(recordTitle(customerMeta, { ...customerRecord, values: { name: null } })).toBe('');
  });
});

describe('explainTargetFor', () => {
  it('a balance hint explains the party balance of the record or row id (E1)', () => {
    expect(explainTargetFor({ kind: 'balance', party: 'customer' }, 'cust-1', customerRecord.values)).toEqual({
      kind: 'balance',
      party: { kind: 'customer', id: 'cust-1' },
    });
  });

  it('a document hint explains the document whose number is in the hinted field', () => {
    expect(explainTargetFor({ kind: 'document', numberField: 'no' }, 'inv-SI-1', invoiceRecord.values)).toEqual({
      kind: 'document',
      documentNo: 'SI-1',
    });
  });

  it('a document hint without a number has nothing to explain: null', () => {
    // A draft without a number has no entries; explaining documentNo "" would ask for nonsense.
    expect(explainTargetFor({ kind: 'document', numberField: 'no' }, 'inv-1', { no: '' })).toBeNull();
    expect(explainTargetFor({ kind: 'document', numberField: 'no' }, 'inv-1', {})).toBeNull();
    expect(explainTargetFor({ kind: 'document', numberField: 'no' }, 'inv-1', { no: null })).toBeNull();
  });
});

describe('actionsFor', () => {
  it('offers Credit only while the invoice is posted (V4: an invoice is credited once)', () => {
    expect(actionsFor(invoiceMeta, invoiceRecord).map((a) => a.command)).toEqual(['sales.post-credit-memo']);
    const credited = { ...invoiceRecord, values: { ...invoiceRecord.values, status: 'credited' } };
    expect(actionsFor(invoiceMeta, credited)).toEqual([]);
  });

  it('actions without a condition always apply, in their declared order', () => {
    const meta: RecordMeta = {
      ...customerMeta,
      actions: [
        { command: 'customer.update', prefill: {} },
        { command: 'customer.block', prefill: {}, when: { field: 'blocked', equals: 'false' } },
        { command: 'customer.restore-version', prefill: {} },
      ],
    };
    expect(actionsFor(meta, customerRecord).map((a) => a.command)).toEqual(['customer.update', 'customer.restore-version']);
    expect(actionsFor(meta, { ...customerRecord, values: { blocked: 'false' } }).map((a) => a.command)).toEqual([
      'customer.update',
      'customer.block',
      'customer.restore-version',
    ]);
  });

  it('an action with `unless` is not offered while that field has a value (Create invoice, once per quote)', () => {
    const meta: RecordMeta = {
      ...customerMeta,
      actions: [{ command: 'sales.post-invoice', prefill: {}, when: { field: 'status', equals: 'accepted' }, unless: { field: 'invoiceNo' } }],
    };
    const accepted = { ...customerRecord, values: { status: 'accepted', invoiceNo: null } };
    expect(actionsFor(meta, accepted).map((a) => a.command)).toEqual(['sales.post-invoice']);
    expect(actionsFor(meta, { ...accepted, values: { status: 'accepted', invoiceNo: '' } }).map((a) => a.command)).toEqual(['sales.post-invoice']);
    expect(actionsFor(meta, { ...accepted, values: { status: 'accepted', invoiceNo: { id: 'SI-1', label: 'SI-1' } } })).toEqual([]);
    expect(actionsFor(meta, { ...accepted, values: { status: 'sent' } })).toEqual([]);
  });

  it('a record type without actions has none', () => {
    const meta: RecordMeta = { ...customerMeta, actions: undefined };
    expect(actionsFor(meta, customerRecord)).toEqual([]);
  });
});

describe('prefillFor', () => {
  const credit = invoiceMeta.actions![0]!;
  const edit = customerMeta.actions![0]!;

  it('Credit: the invoice number is copied into invoiceNo; $today is the given date (U6)', () => {
    // The real sales.post-credit-memo names the invoice by its number (a text field), so the number
    // is copied as it is.
    expect(prefillFor(credit, salesPostCreditMemo, invoiceMeta, invoiceRecord, '2026-11-05')).toEqual({
      invoiceNo: 'SI-1',
      postingDate: '2026-11-05',
    });
  });

  it('$self of a document is a reference labelled with its number, not its id', () => {
    const action = { command: 'sales.reverse', prefill: { invoice: '$self' } };
    const command = {
      ...salesPostCreditMemo,
      fields: [{ name: 'invoice', type: 'reference' as const, required: true, reference: { entity: 'sales-invoice' }, label: { en: 'Invoice', et: 'Arve' } }],
    };
    const record = { ...invoiceRecord, id: 'inv-7' };
    expect(prefillFor(action, command, invoiceMeta, record, '2026-11-05')).toEqual({ invoice: { id: 'inv-7', label: 'SI-1' } });
  });

  it('$self of a record without a number field is labelled with its title', () => {
    const prefill = prefillFor(edit, customerUpdate, customerMeta, customerRecord, '2026-11-05');
    expect(prefill['customerId']).toEqual({ id: 'cust-1', label: 'Põhja Puit OÜ' });
  });

  it('a field name copies the record\'s value', () => {
    const prefill = prefillFor(edit, customerUpdate, customerMeta, customerRecord, '2026-11-05');
    expect(prefill['name']).toBe('Põhja Puit OÜ');
    expect(prefill['paymentTermsDays']).toBe('14');
    expect(prefill['vatNumber']).toBe('EE100000001');
  });

  it('a plain value given to a reference field becomes { id, label } so the lookup shows it', () => {
    const prefill = prefillFor(edit, customerUpdate, customerMeta, customerRecord, '2026-11-05');
    expect(prefill['postingGroup']).toEqual({ id: 'DOMESTIC', label: 'DOMESTIC' });
  });

  it('a reference value ({ id, label }) is kept as it is', () => {
    const record = { ...customerRecord, values: { ...customerRecord.values, postingGroup: { id: 'EU', label: 'EU customers' } } };
    const prefill = prefillFor(edit, customerUpdate, customerMeta, record, '2026-11-05');
    expect(prefill['postingGroup']).toEqual({ id: 'EU', label: 'EU customers' });
  });

  it("a record's lines prefill the command's lines with its line fields; amounts are dropped, dimensions kept", () => {
    // A quote's lines become the invoice form's lines (CRM spec R37, R40): the server refuses members it does not know.
    const text = (name: string) => ({ name, type: 'text' as const, required: true, label: { en: name, et: name } });
    const ref = (name: string, entity: string) => ({ ...text(name), type: 'reference' as const, reference: { entity } });
    const command = {
      ...salesPostCreditMemo,
      name: 'sales.post-invoice',
      fields: [
        {
          name: 'lines',
          type: 'lines' as const,
          required: true,
          label: { en: 'Lines', et: 'Read' },
          fields: [text('description'), { ...text('quantity'), type: 'decimal' as const }, { ...text('unitPrice'), type: 'decimal' as const }, ref('productGroup', 'product-posting-group'), ref('taxCategory', 'tax-category')],
        },
      ],
    };
    const action = { command: 'sales.post-invoice', prefill: { lines: 'lines' } };
    const dimensions = [{ dimension: 'DEPT', value: 'SALES' }];
    const record = {
      ...invoiceRecord,
      values: {
        lines: [
          { lineNo: '1', description: 'Consulting', quantity: '3', unitPrice: '100.00', productGroup: 'SERVICES', taxCategory: 'STANDARD', dimensions, taxRate: '24', amount: '300.00', taxAmount: '72.00' },
          { lineNo: '2', description: 'Travel', quantity: '1', unitPrice: '50.00', productGroup: 'SERVICES', taxCategory: 'STANDARD', dimensions: null, taxRate: '24', amount: '50.00', taxAmount: '12.00' },
        ],
      },
    };

    expect(prefillFor(action, command, invoiceMeta, record, '2026-11-05')).toEqual({
      lines: [
        { description: 'Consulting', quantity: '3', unitPrice: '100.00', productGroup: { id: 'SERVICES', label: 'SERVICES' }, taxCategory: { id: 'STANDARD', label: 'STANDARD' }, dimensions },
        { description: 'Travel', quantity: '1', unitPrice: '50.00', productGroup: { id: 'SERVICES', label: 'SERVICES' }, taxCategory: { id: 'STANDARD', label: 'STANDARD' } },
      ],
    });
  });

  it('missing values are left out, so the form does not send a blank over an existing value', () => {
    const record = { ...customerRecord, values: { name: 'Põhja Puit OÜ' } };
    const prefill = prefillFor(edit, customerUpdate, customerMeta, record, '2026-11-05');
    expect(prefill).toEqual({ customerId: { id: 'cust-1', label: 'Põhja Puit OÜ' }, expectedVersion: 3, name: 'Põhja Puit OÜ' });
    expect('vatNumber' in prefill).toBe(false);
    expect('postingGroup' in prefill).toBe(false);
  });
});

describe('recordForStreams', () => {
  it('the first stream whose category is a record type leads to that record', () => {
    expect(recordForStreams(['sales.invoice/SI-1'], [customerMeta, invoiceMeta])).toEqual({ entity: 'sales-invoice', id: 'SI-1' });
    expect(recordForStreams(['ledger/2026', 'sales.invoice/SI-1', 'sales.customer/cust-1'], [customerMeta, invoiceMeta])).toEqual({
      entity: 'sales-invoice',
      id: 'SI-1',
    });
  });

  it('maps the stream category to the record type\'s entity, which may differ from it', () => {
    const invoice: RecordMeta = { ...invoiceMeta, entity: 'invoice', stream: 'sales.invoice' };
    expect(recordForStreams(['sales.invoice/SI-1'], [invoice])).toEqual({ entity: 'invoice', id: 'SI-1' });
  });

  it('matches the whole category, not a prefix', () => {
    expect(recordForStreams(['sales.invoice-draft/d-1'], [invoiceMeta])).toBeNull();
    expect(recordForStreams(['sales/SI-1'], [invoiceMeta])).toBeNull();
  });

  it('null when no stream belongs to a record type, or there are none', () => {
    expect(recordForStreams(['ledger/2026', 'tax.rate/EE-24'], [customerMeta, invoiceMeta])).toBeNull();
    expect(recordForStreams([], [customerMeta, invoiceMeta])).toBeNull();
    expect(recordForStreams(['sales.invoice/SI-1'], [])).toBeNull();
  });
});

describe('fieldLabel', () => {
  it('the label of a record field in both languages', () => {
    expect(fieldLabel(customerMeta, 'paymentTermsDays')).toEqual({ en: 'Payment terms (days)', et: 'Maksetähtaeg (päeva)' });
  });

  it('a nested path takes the label of its top-level field', () => {
    expect(fieldLabel(customerMeta, 'address.city')).toEqual({ en: 'Address', et: 'Aadress' });
  });

  it('an unknown path is made readable rather than shown as code', () => {
    expect(fieldLabel(customerMeta, 'creditLimitDays')).toEqual({ en: 'Credit limit days', et: 'Credit limit days' });
  });
});

describe('formatFieldValue', () => {
  const balance = field(customerMeta, 'balance');
  const quantity = invoiceMeta.fields.find((f) => f.name === 'lines')!.fields!.find((f) => f.name === 'quantity')!;
  const days = field(customerMeta, 'paymentTermsDays');
  const postingDate = field(invoiceMeta, 'postingDate');
  const status = field(invoiceMeta, 'status');
  const customer = field(invoiceMeta, 'customerId');
  const name = field(customerMeta, 'name');
  const flag: FieldMeta = { name: 'blocked', type: 'boolean', required: false, label: { en: 'Blocked', et: 'Blokeeritud' } };

  it('money is padded to 2 decimals and formatted for the language', () => {
    expect(formatFieldValue(balance, '372', 'en', words)).toBe('372.00');
    expect(formatFieldValue(balance, '1234.5', 'en', words)).toBe('1,234.50');
    expect(formatFieldValue(balance, '1234.5', 'et', words)).toBe(`1${NBSP}234,50`);
  });

  it('money pads to its own scale when it has one', () => {
    expect(formatFieldValue({ ...balance, scale: 3 }, '1.5', 'en', words)).toBe('1.500');
  });

  it('a decimal quantity shows its own decimals without trailing zeros (3.000 reads as 3)', () => {
    expect(formatFieldValue(quantity, '3.000', 'en', words)).toBe('3');
    expect(formatFieldValue(quantity, '2.50', 'en', words)).toBe('2.5');
    expect(formatFieldValue(quantity, '2.50', 'et', words)).toBe('2,5');
    expect(formatFieldValue(quantity, '1234.500', 'en', words)).toBe('1,234.5');
  });

  it('an integer is formatted', () => {
    expect(formatFieldValue(days, '14', 'en', words)).toBe('14');
    expect(formatFieldValue(days, '14', 'et', words)).toBe('14');
  });

  it('a date follows the language', () => {
    expect(formatFieldValue(postingDate, '2026-11-05', 'en', words)).toBe('2026-11-05');
    expect(formatFieldValue(postingDate, '2026-11-05', 'et', words)).toBe('05.11.2026');
  });

  it('an enum shows its option label', () => {
    expect(formatFieldValue(status, 'posted', 'en', words)).toBe('Posted');
    expect(formatFieldValue(status, 'credited', 'et', words)).toBe('Krediteeritud');
  });

  it('a reference shows its label, or the id when the value is plain', () => {
    expect(formatFieldValue(customer, { id: 'cust-1', label: 'Põhja Puit OÜ' }, 'en', words)).toBe('Põhja Puit OÜ');
    expect(formatFieldValue(customer, 'cust-1', 'en', words)).toBe('cust-1');
  });

  it('a boolean is Yes or No in the given words', () => {
    expect(formatFieldValue(flag, true, 'en', words)).toBe('Yes');
    expect(formatFieldValue(flag, false, 'en', words)).toBe('No');
    expect(formatFieldValue(flag, true, 'et', { yes: 'Jah', no: 'Ei' })).toBe('Jah');
  });

  it('text is shown as it is', () => {
    expect(formatFieldValue(name, 'Põhja Puit OÜ', 'et', words)).toBe('Põhja Puit OÜ');
  });

  it.each([null, undefined, ''])('%j shows nothing', (value) => {
    for (const f of [balance, quantity, postingDate, status, customer, name]) {
      expect(formatFieldValue(f, value, 'en', words), f.name).toBe('');
    }
  });

  it('a value that is not a canonical decimal or an ISO date is shown as it is, never as a guess', () => {
    expect(formatFieldValue(balance, 'n/a', 'en', words)).toBe('n/a');
    expect(formatFieldValue(quantity, '1,5', 'en', words)).toBe('1,5');
    expect(formatFieldValue(postingDate, 'soon', 'et', words)).toBe('soon');
  });

  it('without field metadata a text value is shown as it is', () => {
    expect(formatFieldValue(undefined, 'SI-1', 'en', words)).toBe('SI-1');
  });
});
