import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen, waitFor } from '@testing-library/react';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import { serializeCommand } from '../api/serialize';
import type { CommandMeta, FieldMeta } from '../contracts/types';
import { fakeClient, result } from '../test/fixtures';
import { renderIn } from '../test/render';
import { FormRenderer } from './FormRenderer';
import type { ViewDefinition } from './viewDefinition';

// Spec fx-payments-write-off FX30-FX31 (docs/specs/fx-payments-write-off.md, #372): the *Record payment made* form on the
// REAL payment.record-made contract. A USD invoice paid by card from the EUR account: the person types the USD amount
// and, next to the currency, the EUR the bank actually took ("Amount in account currency"), which is money in the
// company's currency. contracts/ui-metadata.json is generated from the C# record (design rule 5), so these tests fail
// until the payments module has bankAmount and the contracts are regenerated.

type Client = ReturnType<typeof fakeClient>;

const uiMetadataText = readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8');
const catalog = adaptCatalog(parseJsonExact(uiMetadataText));

function command(name: string): CommandMeta {
  const c = catalog.commands.find((x) => x.name === name);
  if (!c) throw new Error(`the real metadata has no command ${name}`);
  return c;
}
function field(fields: FieldMeta[], name: string): FieldMeta {
  const f = fields.find((x) => x.name === name);
  if (!f) throw new Error(`no field ${name}; there are ${fields.map((x) => x.name).join(', ')}`);
  return f;
}

/** The designed payment-made form (view payment.pay) with the bank amount after the currency (FX31). */
const payView: ViewDefinition = {
  id: 'payment.pay',
  version: 1,
  kind: 'form',
  title: { en: 'Record payment made', et: 'Registreeri tasumine' },
  command: 'payment.record-made',
  preview: 'journal-lines',
  sections: [
    {
      id: 'header',
      columns: 2,
      fields: [
        { field: 'vendorId' },
        { field: 'postingDate' },
        { field: 'bankAccount' },
        { field: 'amount' },
        { field: 'currency' },
        { field: 'bankAmount' },
        { field: 'reference' },
      ],
    },
    { id: 'applications', title: { en: 'Applies to', et: 'Seotud dokumendid' }, columns: 1, fields: [{ field: 'applications' }] },
  ],
};

function client(): Client {
  const c = fakeClient();
  c.lookup.mockResolvedValue([]);
  c.execute.mockResolvedValue(result({ status: 'committed', numbers: [{ series: 'PM', number: 'PM-1', preview: false }] }));
  return c;
}

function renderPay(initialValues: Record<string, unknown>) {
  const c = client();
  const utils = renderIn(
    <FormRenderer
      companyId="co-1"
      width={1280}
      currency="EUR"
      simulateDelay={0}
      command={command('payment.record-made')}
      view={payView}
      initialValues={{ vendorId: { id: 'vendor-1', label: 'Antares Cloud Inc' }, postingDate: '2026-11-20', bankAccount: { id: '1020', label: '1020' }, ...initialValues }}
      client={c}
    />,
    'en',
  );
  return { client: c, ...utils };
}

describe('FX30 the real payment contracts carry the amount in the account currency', () => {
  it.each(['payment.record-received', 'payment.record-made'])('%s has bankAmount: optional money in the company currency', (name) => {
    const bankAmount = field(command(name).fields, 'bankAmount');
    expect(bankAmount).toMatchObject({ type: 'money', required: false, label: { en: 'Amount in account currency', et: 'Summa konto valuutas' } });
    expect(bankAmount.currencyField, 'the bank amount is in the base currency, not in the payment currency').toBeUndefined();
  });

  it('each application can write off the rest', () => {
    const applications = field(command('payment.record-made').fields, 'applications');
    expect(field(applications.fields ?? [], 'writeOffRemainder')).toMatchObject({ required: false, label: { en: 'Write off the rest', et: 'Kanna jääk maha' } });
  });

  it('settlement.write-off asks for the item, the date and a reason', () => {
    const fields = command('settlement.write-off').fields;
    expect(field(fields, 'documentNo')).toMatchObject({ type: 'reference', required: true, reference: { entity: 'open-item' } });
    expect(field(fields, 'reason')).toMatchObject({ required: true, label: { en: 'Reason', et: 'Põhjus' } });
  });
});

describe('FX31 the Record payment made form with a USD invoice paid from the EUR account', () => {
  it('posts the USD amount with the EUR amount the bank took', async () => {
    // [SCENARIO] FX31 then FX1: 1116.43 USD paid as 1003.91 EUR.
    const { user, client: c } = renderPay({ amount: '1116.43', currency: 'USD' });
    await user.type(screen.getByRole('textbox', { name: /^Amount in account currency/ }), '1003.91');
    await user.click(screen.getByRole('button', { name: 'Record payment made' }));

    await waitFor(() => expect(c.execute).toHaveBeenCalledTimes(1));
    const [name, payload] = c.execute.mock.calls[0]!;
    expect(name).toBe('payment.record-made');
    const body = JSON.parse(serializeCommand(command('payment.record-made'), payload)) as Record<string, unknown>;
    expect(body['amount']).toBe(1116.43);
    expect(body['currency']).toBe('USD');
    expect(body['bankAmount']).toBe(1003.91);
  });

  it('sends no bank amount (null) when the field is left empty', async () => {
    const { user, client: c } = renderPay({ amount: '434', currency: 'EUR' });
    await user.click(screen.getByRole('button', { name: 'Record payment made' }));

    await waitFor(() => expect(c.execute).toHaveBeenCalledTimes(1));
    const body = JSON.parse(serializeCommand(command('payment.record-made'), c.execute.mock.calls[0]![1])) as Record<string, unknown>;
    expect(body['bankAmount'] ?? null, 'an empty bank amount is never "" or 0, which the server would refuse').toBeNull();
  });
});
