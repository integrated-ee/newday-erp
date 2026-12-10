import type { RecordAction, RecordData } from '../contracts/types';
import { customerMeta, customerRecord, customerUpdate, invoiceMeta, invoiceRecord, salesPostCreditMemo } from '../test/recordFixtures';
import { applyFieldHints } from '../views/fieldHints';
import type { ViewDefinition } from '../views/viewDefinition';
import { prefillFor } from './recordModel';

// `$version` (real contracts, #207): customer.update takes `expectedVersion` and refuses a stale edit with
// customer.version-conflict. The Edit action must hand over the version of the record the person is
// looking at - if it sent nothing, or a guess, two people editing the same customer would silently
// overwrite each other's changes, which is exactly what optimistic concurrency is there to stop.

const edit = customerMeta.actions!.find((a) => a.command === 'customer.update')!;
const versionOnly: RecordAction = { command: 'customer.update', prefill: { customerId: '$self', expectedVersion: '$version' } };

describe('prefillFor: $version', () => {
  it('gives the record\'s current version as a number', () => {
    const record: RecordData = { ...customerRecord, version: 7 };
    const prefill = prefillFor(versionOnly, customerUpdate, customerMeta, record, '2026-11-05');
    expect(prefill['expectedVersion'], 'expectedVersion must be the version of the record on screen').toBe(7);
    expect(typeof prefill['expectedVersion'], 'the contract field is an integer, not text').toBe('number');
  });

  it('version 0 is a version, not a missing value', () => {
    // "Missing values are left out" must not drop a real 0: the server would then skip the check.
    const record: RecordData = { ...customerRecord, version: 0 };
    expect(prefillFor(versionOnly, customerUpdate, customerMeta, record, '2026-11-05')['expectedVersion']).toBe(0);
  });

  it('comes from the record\'s version, never from a field value named "version"', () => {
    const record: RecordData = { ...customerRecord, version: 4, values: { ...customerRecord.values, version: '99', expectedVersion: '98' } };
    expect(prefillFor(versionOnly, customerUpdate, customerMeta, record, '2026-11-05')['expectedVersion']).toBe(4);
  });

  it('the customer Edit action: $self, $version and the record\'s values together (U3)', () => {
    const prefill = prefillFor(edit, customerUpdate, customerMeta, customerRecord, '2026-11-05');
    expect(prefill).toMatchObject({
      customerId: { id: 'cust-1', label: 'Põhja Puit OÜ' },
      expectedVersion: customerRecord.version,
      name: 'Põhja Puit OÜ',
      paymentTermsDays: '14',
    });
  });
});

describe('prefillFor with the view\'s hints applied (the action page)', () => {
  /** The credit memo view: the invoice number is picked from the sales-invoice lookup. */
  const creditView: ViewDefinition = {
    id: 'sales.credit-memo',
    version: 1,
    kind: 'form',
    title: { en: 'Credit memo', et: 'Kreeditarve' },
    command: 'sales.post-credit-memo',
    fieldHints: { invoiceNo: { lookup: 'sales-invoice' } },
  };
  const credit = invoiceMeta.actions!.find((a) => a.command === 'sales.post-credit-memo')!;

  it('on the contract alone, the invoice number is copied as plain text', () => {
    expect(prefillFor(credit, salesPostCreditMemo, invoiceMeta, invoiceRecord, '2026-11-05')).toEqual({ invoiceNo: 'SI-1', postingDate: '2026-11-05' });
  });

  it('with the view\'s lookup hint, the number becomes { id, label } so the picker shows SI-1', () => {
    // [SCENARIO] The action page prefills the command as the view shows it. The credit memo opens with
    // "SI-1" already in the Invoice no. picker (U6), not an empty picker and not a raw string the
    // picker cannot display.
    const hinted = applyFieldHints(salesPostCreditMemo, creditView);
    expect(prefillFor(credit, hinted, invoiceMeta, invoiceRecord, '2026-11-05')).toEqual({
      invoiceNo: { id: 'SI-1', label: 'SI-1' },
      postingDate: '2026-11-05',
    });
  });
});

describe('prefillFor: a literal value', () => {
  // "Send e-invoice" on a sales invoice (spec e-invoicing N79): the command needs the document type, which the record
  // has no field for, so the action gives it as a literal (`=sales-invoice`) beside the number from the record.
  const send: RecordAction = { command: 'e-invoice.send', prefill: { documentType: '=sales-invoice', documentNo: 'no' } };
  const sendCommand = {
    ...salesPostCreditMemo,
    name: 'e-invoice.send',
    fields: [
      { name: 'documentType', type: 'text', required: true, label: { en: 'Document type', et: 'Dokumendi liik' } },
      { name: 'documentNo', type: 'text', required: true, label: { en: 'Document no.', et: 'Dokumendi nr' } },
    ],
  } as typeof salesPostCreditMemo;

  it('gives the text after the equals sign, and the record field as before', () => {
    expect(prefillFor(send, sendCommand, invoiceMeta, invoiceRecord, '2026-11-05')).toEqual({ documentType: 'sales-invoice', documentNo: 'SI-1' });
  });

  it('never reads a record field named like the literal', () => {
    const record: RecordData = { ...invoiceRecord, values: { ...invoiceRecord.values, '=sales-invoice': 'oops', 'sales-invoice': 'oops' } };
    expect(prefillFor(send, sendCommand, invoiceMeta, record, '2026-11-05')['documentType']).toBe('sales-invoice');
  });
});
