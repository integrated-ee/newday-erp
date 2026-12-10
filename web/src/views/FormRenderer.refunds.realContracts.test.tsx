import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen, waitFor } from '@testing-library/react';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import { serializeCommand } from '../api/serialize';
import type { CommandMeta, FieldMeta } from '../contracts/types';
import { fakeClient, result } from '../test/fixtures';
import { renderIn } from '../test/render';
import { FormRenderer } from './FormRenderer';
import { validateView } from './validateView';
import type { ViewDefinition } from './viewDefinition';

// Spec refunds RF53-RF54 (docs/specs/refunds.md, #401): the *Record refund from vendor* and *Record refund to customer*
// forms on the REAL payment.record-vendor-refund / payment.record-customer-refund contracts. A vendor's card refund comes
// back in EUR for a USD over-payment: the person types the USD amount and, next to the currency, the EUR the bank
// credited. contracts/ui-metadata.json is generated from the C# records (design rule 5), so these tests fail until the
// payments module registers the two commands and the contracts are regenerated.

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

/**
 * The SHIPPED view of a refund form (RF53). Views are not part of contracts/ui-metadata.json: the server serves them from
 * the payments module's C# view definitions (GET /views), so the test reads them from that source, the JSON raw string
 * literal whose id is the view's. A change to the shipped form is a change these tests see.
 */
const paymentViewsSource = readFileSync(resolve(process.cwd(), '../src/NewDay.Modules.Payments/PaymentViews.cs'), 'utf-8');
function shippedView(id: string): ViewDefinition {
  const literals = paymentViewsSource.split('"""').filter((_, i) => i % 2 === 1);
  const views = literals.map((text) => JSON.parse(text) as ViewDefinition).filter((v) => v.id === id);
  if (views.length !== 1) throw new Error(`the payments module ships ${views.length} views with id ${id}`);
  return views[0]!;
}

const vendorRefundView = shippedView('payment.vendor-refund');

function client(): Client {
  const c = fakeClient();
  c.lookup.mockResolvedValue([]);
  c.execute.mockResolvedValue(result({ status: 'committed', numbers: [{ series: 'PR', number: 'PR-1', preview: false }] }));
  return c;
}

function renderVendorRefund(initialValues: Record<string, unknown>) {
  const c = client();
  const utils = renderIn(
    <FormRenderer
      companyId="co-1"
      width={1280}
      currency="EUR"
      simulateDelay={0}
      command={command('payment.record-vendor-refund')}
      view={vendorRefundView}
      initialValues={{ vendorId: { id: 'vendor-1', label: 'Antares Cloud Inc' }, postingDate: '2026-11-25', bankAccount: { id: '1020', label: '1020' }, ...initialValues }}
      client={c}
    />,
    'en',
  );
  return { client: c, ...utils };
}

describe('RF the real refund contracts', () => {
  it.each(['payment.vendor-refund', 'payment.customer-refund'])('the shipped view %s is valid against the real contracts', (id) => {
    expect(validateView(shippedView(id), catalog)).toEqual([]);
  });

  it('payment.record-vendor-refund asks for a vendor (a vendor picker), labelled in English and Estonian', () => {
    const c = command('payment.record-vendor-refund');
    expect(c.label).toMatchObject({ en: 'Record refund from vendor', et: 'Registreeri hankija tagasimakse' });
    expect(field(c.fields, 'vendorId')).toMatchObject({ type: 'reference', required: true, reference: { entity: 'vendor' } });
    expect(c.fields.map((f) => f.name)).not.toContain('customerId');
  });

  it('payment.record-customer-refund asks for a customer (a customer picker)', () => {
    const c = command('payment.record-customer-refund');
    expect(c.label).toMatchObject({ en: 'Record refund to customer', et: 'Registreeri tagasimakse kliendile' });
    expect(field(c.fields, 'customerId')).toMatchObject({ type: 'reference', required: true, reference: { entity: 'customer' } });
    expect(c.fields.map((f) => f.name)).not.toContain('vendorId');
  });

  it.each(['payment.record-vendor-refund', 'payment.record-customer-refund'])('%s has the bank amount in the company currency and open-item applications', (name) => {
    const fields = command(name).fields;
    expect(field(fields, 'bankAmount')).toMatchObject({ type: 'money', required: false, label: { en: 'Amount in account currency', et: 'Summa konto valuutas' } });
    expect(field(fields, 'bankAmount').currencyField, 'the bank amount is in the base currency').toBeUndefined();
    const applications = field(fields, 'applications');
    expect(field(applications.fields ?? [], 'documentNo')).toMatchObject({ type: 'reference', reference: { entity: 'open-item' } });
  });
});

describe('RF54 the Record refund from vendor form with a USD refund credited in EUR', () => {
  it('posts the USD amount with the EUR amount the bank credited', async () => {
    // [SCENARIO] RF54 then RF6: 83.57 USD came back as 76.00 EUR.
    const { user, client: c } = renderVendorRefund({ amount: '83.57', currency: 'USD' });
    await user.type(screen.getByRole('textbox', { name: /^Amount in account currency/ }), '76.00');
    await user.click(screen.getByRole('button', { name: 'Record refund from vendor' }));

    await waitFor(() => expect(c.execute).toHaveBeenCalledTimes(1));
    const [name, payload] = c.execute.mock.calls[0]!;
    expect(name).toBe('payment.record-vendor-refund');
    const body = JSON.parse(serializeCommand(command('payment.record-vendor-refund'), payload)) as Record<string, unknown>;
    expect(body['vendorId']).toBe('vendor-1');
    expect(body['amount']).toBe(83.57);
    expect(body['currency']).toBe('USD');
    expect(body['bankAmount']).toBe(76);
    expect(body).not.toHaveProperty('customerId');
  });

  it('sends no bank amount (null) when the field is left empty', async () => {
    const { user, client: c } = renderVendorRefund({ amount: '200', currency: 'EUR' });
    await user.click(screen.getByRole('button', { name: 'Record refund from vendor' }));

    await waitFor(() => expect(c.execute).toHaveBeenCalledTimes(1));
    const body = JSON.parse(serializeCommand(command('payment.record-vendor-refund'), c.execute.mock.calls[0]![1])) as Record<string, unknown>;
    expect(body['bankAmount'] ?? null, 'an empty bank amount is never "" or 0, which the server would refuse').toBeNull();
  });
});
