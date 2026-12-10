import type { RecordMeta } from '../contracts/types';
import { invoiceJournal, result } from '../test/fixtures';
import { allRecords, customerMeta } from '../test/recordFixtures';
import { landingAfterCommit } from './landing';

// Spec ui-polish U50-U52 (#250 item 1): after posting, the person landed on an in-between page ("Done · SI-2 ·
// Events: sales.invoice-posted") instead of the posted invoice. A commit that makes or changes one record now lands
// on it with a short notice; event names are never shown. "Posted {number}" when the commit posted journal lines and
// drew a number; "Saved {number}" when it drew a number but posted nothing (a quote); "Saved" otherwise.

const openItemMeta: RecordMeta = {
  entity: 'open-item',
  label: { en: 'Open item', et: 'Avatud kanne' },
  stream: 'payments.open-item',
  titleField: 'number',
  numberField: 'number',
  fields: [],
};

const records = [...allRecords, openItemMeta];

describe('landingAfterCommit (U50-U52)', () => {
  it('U50: a posted invoice lands on its record with "Posted SI-2"', () => {
    const landing = landingAfterCommit(
      result({
        status: 'committed',
        events: [{ type: 'sales.invoice-posted', stream: 'sales.invoice/SI-2', data: { no: 'SI-2' } }],
        numbers: [{ series: 'SI', number: 'SI-2', preview: false }],
        journalLines: invoiceJournal,
      }),
      records,
    );

    expect(landing).toEqual({
      entity: 'sales-invoice',
      id: 'SI-2',
      path: '/records/sales-invoice/SI-2',
      notice: { en: 'Posted SI-2', et: 'Kinnitatud SI-2' },
    });
  });

  it('U50: a credit memo lands on the credit memo, not on the invoice it credits', () => {
    const landing = landingAfterCommit(
      result({
        status: 'committed',
        events: [
          { type: 'sales.credit-memo-posted', stream: 'sales.credit-memo/SC-1', data: {} },
          { type: 'sales.invoice-credited', stream: 'sales.invoice/SI-1', data: {} },
        ],
        numbers: [{ series: 'SC', number: 'SC-1', preview: false }],
        journalLines: invoiceJournal,
      }),
      records,
    );

    expect(landing?.path).toBe('/records/sales-credit-memo/SC-1');
    expect(landing?.notice).toEqual({ en: 'Posted SC-1', et: 'Kinnitatud SC-1' });
  });

  it('U50: a payment lands on its open item; the company prefix of the real server\'s stream key is dropped', () => {
    const landing = landingAfterCommit(
      result({
        status: 'committed',
        events: [
          { type: 'payment.received', stream: 'payments.payment/0d000000-0000-4000-8000-0000000000c1:PR-1', data: {} },
          { type: 'payments.open-item-opened', stream: 'payments.open-item/0d000000-0000-4000-8000-0000000000c1:PR-1', data: {} },
        ],
        numbers: [{ series: 'PR', number: 'PR-1', preview: false }],
        journalLines: invoiceJournal,
      }),
      records,
    );

    expect(landing).toMatchObject({ entity: 'open-item', id: 'PR-1', path: '/records/open-item/PR-1', notice: { en: 'Posted PR-1', et: 'Kinnitatud PR-1' } });
  });

  it('U51: a document that drew a number but posted nothing (a quote) is "Saved SQ-1", not "Posted"', () => {
    const quoteMeta: RecordMeta = { entity: 'sales-quote', label: { en: 'Quote', et: 'Pakkumine' }, stream: 'sales.quote', titleField: 'number', fields: [] };
    const landing = landingAfterCommit(
      result({
        status: 'committed',
        events: [{ type: 'sales.quote-created', stream: 'sales.quote/q-1', data: {} }],
        numbers: [{ series: 'SQ', number: 'SQ-1', preview: false }],
      }),
      [...records, quoteMeta],
    );

    expect(landing).toEqual({ entity: 'sales-quote', id: 'q-1', path: '/records/sales-quote/q-1', notice: { en: 'Saved SQ-1', et: 'Salvestatud SQ-1' } });
  });

  it('U51: creating or changing a customer lands on it with "Saved" (no number was drawn)', () => {
    const landing = landingAfterCommit(
      result({ status: 'committed', events: [{ type: 'customer.created', stream: 'sales.customer/cust-9', data: {} }] }),
      records,
    );

    expect(landing).toEqual({ entity: 'customer', id: 'cust-9', path: '/records/customer/cust-9', notice: { en: 'Saved', et: 'Salvestatud' } });
  });

  it('U50: preview numbers are never named in the notice', () => {
    const landing = landingAfterCommit(
      result({
        status: 'committed',
        events: [{ type: 'customer.updated', stream: 'sales.customer/cust-1', data: {} }],
        numbers: [{ series: 'SI', number: 'SI-9', preview: true }],
        journalLines: invoiceJournal,
      }),
      records,
    );

    expect(landing?.notice).toEqual({ en: 'Saved', et: 'Salvestatud' });
  });

  it('U50: the record id is encoded in the path', () => {
    const landing = landingAfterCommit(
      result({ status: 'committed', events: [{ type: 'customer.created', stream: 'sales.customer/a b&c', data: {} }] }),
      [customerMeta],
    );

    expect(landing?.path).toBe('/records/customer/a%20b%26c');
    expect(landing?.id).toBe('a b&c');
  });

  it('U52: a command whose events name no record type stays on the result page', () => {
    const landing = landingAfterCommit(
      result({ status: 'committed', events: [{ type: 'period.closed', stream: 'period/0d000000-0000-4000-8000-0000000000c1', data: {} }] }),
      records,
    );

    expect(landing).toBeNull();
  });

  it('a refusal or a simulation never lands anywhere', () => {
    const events = [{ type: 'sales.invoice-posted', stream: 'sales.invoice/SI-2', data: {} }];

    expect(landingAfterCommit(result({ status: 'refused', events }), records)).toBeNull();
    expect(landingAfterCommit(result({ status: 'simulated', events, numbers: [{ series: 'SI', number: 'SI-2', preview: true }] }), records)).toBeNull();
  });

  it('events without a stream are skipped', () => {
    const landing = landingAfterCommit(
      result({
        status: 'committed',
        events: [
          { type: 'something.happened', data: {} },
          { type: 'sales.invoice-posted', stream: 'sales.invoice/SI-3', data: {} },
        ],
        numbers: [{ series: 'SI', number: 'SI-3', preview: false }],
      }),
      records,
    );

    expect(landing?.id).toBe('SI-3');
  });
});
