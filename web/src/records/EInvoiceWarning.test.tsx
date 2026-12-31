import { screen, waitFor } from '@testing-library/react';
import { ApiError } from '../api/http';
import type { RecordData, RecordMeta } from '../contracts/types';
import { fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { EInvoiceWarning } from './EInvoiceWarning';

// What ES64a (RecordView.eInvoiceAlreadySent.test.tsx) leaves open, as answered in docs/system/components/Modules.EInvoicing.md:
// which of several attempts decides, a text on an ordinary acceptance, the e-invoice's own page, and a number with characters
// the server escapes.

const WARNING = /The operator already had an invoice with this number/;
const records = [{ entity: 'outbound-e-invoice' }] as unknown as RecordMeta[];

type Attempt = { attempt: number; status: string; alreadySent: boolean; detail: string | null };

const attempt = (n: number, status: string, alreadySent: boolean, detail: string | null = null): Attempt => ({ attempt: n, status, alreadySent, detail });

const data = (entity: string, id: string, values: Record<string, unknown>) => ({ id, entity, stream: `${entity}/${id}`, version: 1, values }) as unknown as RecordData;

const eInvoice = (attempts: Attempt[]) => data('outbound-e-invoice', 'sales-invoice:SI-1', { attempts });

async function open(entity: string, record: RecordData, attempts: Attempt[]) {
  const client = fakeClient();
  client.getRecord.mockResolvedValue(eInvoice(attempts));
  renderIn(<EInvoiceWarning entity={entity} record={record} records={records} client={client} companyId="co-1" refreshed={0} />, 'en');
  await new Promise((done) => setTimeout(done, 20));
  return client;
}

describe('the warning that the operator already had an invoice with this number', () => {
  it.each<[string, Attempt[], boolean]>([
    ['the latest was sent for the first time', [attempt(2, 'sent', false), attempt(1, 'sent', true)], false],
    ['the latest was already there', [attempt(2, 'delivered', true), attempt(1, 'sent', false)], true],
    ['a failed one came after it', [attempt(2, 'failed', false), attempt(1, 'sent', true)], true],
    ['a pending one came after it', [attempt(2, 'requested', false), attempt(1, 'unconfirmed', true)], true],
    ['nothing was sent', [attempt(1, 'failed', false)], false],
    ['an ordinary acceptance has a text', [attempt(1, 'sent', false, 'queued')], false],
  ])('goes by the latest attempt that was sent: %s', async (_, attempts, warns) => {
    await open('sales-invoice', data('sales-invoice', 'SI-1', {}), attempts);

    expect(screen.queryAllByText(WARNING)).toHaveLength(warns ? 1 : 0);
  });

  it("shows on the e-invoice's own page from its record, with the operator's words", async () => {
    const client = await open('outbound-e-invoice', eInvoice([attempt(1, 'sent', true, 'sent on 1 Nov')]), []);

    expect(screen.getByText(WARNING)).toBeInTheDocument();
    expect(screen.getByText('The operator said: sent on 1 Nov')).toBeInTheDocument();
    expect(client.getRecord).not.toHaveBeenCalled();
  });

  it.each([403, 404])('shows nothing when the read answers %d', async (status) => {
    const client = fakeClient();
    client.getRecord.mockRejectedValue(new ApiError('no', status));
    const { container } = renderIn(<EInvoiceWarning entity="sales-invoice" record={data('sales-invoice', 'SI-1', {})} records={records} client={client} companyId="co-1" refreshed={0} />, 'en');
    await new Promise((done) => setTimeout(done, 20));

    expect(container.textContent).toBe('');
  });

  it.each<['en' | 'et', string]>([
    ['en', 'The e-invoice could not be checked. Reload the page.'],
    ['et', 'E-arvet ei õnnestunud kontrollida. Laadi leht uuesti.'],
  ])('%s: says that it could not be checked when the read fails otherwise', async (locale, text) => {
    const client = fakeClient();
    client.getRecord.mockRejectedValue(new ApiError('down', 500));
    renderIn(<EInvoiceWarning entity="sales-invoice" record={data('sales-invoice', 'SI-1', {})} records={records} client={client} companyId="co-1" refreshed={0} />, locale);

    expect(await screen.findByText(text)).toBeInTheDocument();
  });

  it('keeps the warning when a later read of the same document fails, but not for another document', async () => {
    const client = fakeClient();
    client.getRecord.mockResolvedValueOnce(eInvoice([attempt(1, 'sent', true)])).mockRejectedValue(new TypeError('network'));
    const page = (no: string, refreshed: number) => (
      <EInvoiceWarning entity="sales-invoice" record={data('sales-invoice', no, {})} records={records} client={client} companyId="co-1" refreshed={refreshed} />
    );
    const { rerender } = renderIn(page('SI-1', 0));
    expect(await screen.findByText(WARNING)).toBeInTheDocument();

    rerender(page('SI-1', 1));
    await waitFor(() => expect(client.getRecord).toHaveBeenCalledTimes(2));
    await new Promise((done) => setTimeout(done, 20));
    expect(screen.getByText(WARNING)).toBeInTheDocument();

    rerender(page('SI-2', 1));
    expect(await screen.findByText(/could not be checked/)).toBeInTheDocument();
    expect(screen.queryByText(WARNING)).toBeNull();
  });

  it('asks for the e-invoice by the number as the server escapes it, and only for sales documents', async () => {
    const asked = await open('sales-invoice', data('sales-invoice', "A/1 (b)'", {}), []);
    expect(asked.getRecord).toHaveBeenCalledWith('outbound-e-invoice', 'sales-invoice:A%2F1%20%28b%29%27', 'co-1');

    const other = await open('customer', data('customer', 'c-1', {}), []);
    expect(other.getRecord).not.toHaveBeenCalled();
  });
});
