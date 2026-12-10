import type { RecordMeta } from '../contracts/types';
import { customerMeta, invoiceMeta } from '../test/recordFixtures';
import { recordForStreams } from './recordModel';

// The real server keys a company's streams `{companyId}:{id}` (ADR 0008 item 5), while the record
// route takes the plain id: an invoice opens at /records/sales-invoice/SI-1. If the company prefix
// leaked into the id, "Open Sales invoice" and the explain panel's source-document links would point
// at a record that does not exist for the person.

const invoice: RecordMeta = { ...invoiceMeta, stream: 'sales.invoice' };

describe('recordForStreams with company-keyed streams', () => {
  it('drops the company prefix: the id is the document number', () => {
    expect(recordForStreams(['sales.invoice/0d000000-0000-4000-8000-0000000000c1:SI-1'], [customerMeta, invoice])).toEqual({
      entity: invoice.entity,
      id: 'SI-1',
    });
  });

  it('a key without a company prefix is unchanged', () => {
    expect(recordForStreams(['sales.invoice/SI-1'], [customerMeta, invoice])).toEqual({ entity: invoice.entity, id: 'SI-1' });
  });
});
