import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { act, screen, waitFor } from '@testing-library/react';
import { adaptCatalog, adaptRecord, parseJsonExact } from '../api/adapt';
import { ApiError } from '../api/http';
import type { Locale } from '../contracts/types';
import { fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { RecordView } from './RecordView';

// docs/specs/e-invoice-channel-seams.md ES64a (decision 29, #84): the operator already had an invoice with this number. The
// invoice's page warns, because it may be another system's invoice and then the customer never got this one, and shows the
// operator's own words as plain text. The attempts are in the record `outbound-e-invoice` (id `sales-invoice:SI-1`), whose
// attempts have `alreadySent` and `detail`; the invoice's own record has neither.

const WARNING: Record<Locale, string> = {
  en: 'The operator already had an invoice with this number. Check that it is this invoice, not one sent from another system.',
  et: 'Operaatoril oli selle numbriga arve juba olemas. Kontrolli, et see on sama arve, mitte teisest süsteemist saadetud.',
};

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));
const records = catalog.records ?? [];

function attempt(alreadySent: boolean, detail: string | null) {
  return { attempt: 1, status: 'sent', channel: 'toy', format: 'test-json', reason: null, messageId: 'toy-1', error: null, detail, environment: 'test', alreadySent };
}

function eInvoice(type: string, no: string, attempts: ReturnType<typeof attempt>[]) {
  return adaptRecord(
    parseJsonExact(
      JSON.stringify({
        id: `${type}:${no}`,
        entity: 'outbound-e-invoice',
        stream: `e-invoicing.outbound/co-1:${type}:${no}`,
        version: 2,
        values: { id: `${type}:${no}`, documentType: type, documentNo: no, status: 'sent', error: null, attempts, problems: [] },
      }),
    ),
  );
}

/** Opens the document's page; `sent` answers the read of its e-invoice. */
async function open(entity: string, no: string, sent: () => Promise<ReturnType<typeof eInvoice> | null>, locale: Locale = 'en') {
  const meta = records.find((r) => r.entity === entity);
  if (!meta) throw new Error(`the real metadata has no record ${entity}`);
  const document = adaptRecord(
    parseJsonExact(
      JSON.stringify({ id: no, entity, stream: `${entity}/${no}`, version: 1, values: { number: no, customer: { id: 'party-1', label: 'Acme Ltd' }, currency: 'EUR', lines: [] } }),
    ),
  );
  const client = fakeClient();
  client.getRecord.mockImplementation(async (asked, id) => {
    if (asked === entity && id === no) return document;
    return asked === 'outbound-e-invoice' && id === `${entity}:${no}` ? sent() : null;
  });
  client.query.mockImplementation(async (name) =>
    name === 'e-invoice.outbound-list' ? [{ id: `${entity}:${no}`, documentType: entity, documentNo: no, status: 'sent', attempt: 1, channel: 'toy', error: null }] : [],
  );
  renderIn(
    <RecordView
      meta={meta}
      id={no}
      client={client}
      companyId="co-1"
      records={records}
      queries={catalog.queries}
      commands={catalog.commands}
      currency="EUR"
      commandLabel={(c) => c}
      onAction={vi.fn()}
      onOpenRecord={vi.fn()}
      today="2026-11-10"
    />,
    locale,
  );
  await screen.findByRole('heading', { level: 1, name: no });
}

const pageText = () => (document.body.textContent ?? '').replace(/\s+/g, ' ');

const settle = () => act(async () => new Promise((done) => setTimeout(done, 50)));

describe('ES64a: the operator already had an invoice with this number', () => {
  it.each<[Locale, string, string]>([
    ['en', 'sales-invoice', 'SI-1'],
    ['et', 'sales-invoice', 'SI-1'],
    ['en', 'sales-credit-memo', 'SC-1'],
  ])('%s: the page of %s %s warns once, with the operator\'s words', async (locale, entity, no) => {
    await open(entity, no, async () => eInvoice(entity, no, [attempt(true, 'sent on 1 Nov')]), locale);

    await waitFor(() => expect(pageText()).toContain(WARNING[locale]));
    expect(pageText().split(WARNING[locale])).toHaveLength(2);
    expect(pageText()).toContain('sent on 1 Nov');
    expect(pageText()).not.toContain(WARNING[locale === 'en' ? 'et' : 'en']);
  });

  it('shows the operator\'s words as plain text: no markup, no link', async () => {
    const detail = 'sent <b>on 1 Nov</b> <img src=x> https://operator.example/7';
    await open('sales-invoice', 'SI-1', async () => eInvoice('sales-invoice', 'SI-1', [attempt(true, detail)]));

    await waitFor(() => expect(pageText()).toContain(detail));
    expect(Array.from(document.querySelectorAll('b, img')).filter((e) => e.textContent === 'on 1 Nov' || e.getAttribute('src') === 'x')).toEqual([]);
    expect(document.querySelector('a[href*="operator.example"]')).toBeNull();
  });

  it('warns without a text when the operator gave none', async () => {
    await open('sales-invoice', 'SI-1', async () => eInvoice('sales-invoice', 'SI-1', [attempt(true, null)]));

    await waitFor(() => expect(pageText()).toContain(WARNING.en));
    expect(pageText()).not.toMatch(/null|undefined/);
  });

  it.each<[string, () => Promise<ReturnType<typeof eInvoice> | null>]>([
    ['was sent for the first time', async () => eInvoice('sales-invoice', 'SI-1', [attempt(false, null)])],
    ['has no e-invoice', async () => null],
    ['has an e-invoice this person may not read', async () => Promise.reject(new ApiError('Forbidden', 403))],
  ])('no warning, and the page stays, when the invoice %s', async (_, sent) => {
    await open('sales-invoice', 'SI-1', sent);
    await settle();

    expect(pageText()).not.toContain(WARNING.en);
    expect(screen.getByRole('heading', { level: 1, name: 'SI-1' })).toBeInTheDocument();
  });
});
