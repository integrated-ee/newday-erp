import { screen } from '@testing-library/react';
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

  it('asks for the e-invoice by the number as the server escapes it, and only for sales documents', async () => {
    const asked = await open('sales-invoice', data('sales-invoice', "A/1 (b)'", {}), []);
    expect(asked.getRecord).toHaveBeenCalledWith('outbound-e-invoice', 'sales-invoice:A%2F1%20%28b%29%27', 'co-1');

    const other = await open('customer', data('customer', 'c-1', {}), []);
    expect(other.getRecord).not.toHaveBeenCalled();
  });
});
