import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen, waitFor } from '@testing-library/react';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import { serializeCommand } from '../api/serialize';
import type { CommandMeta, FieldMeta, Locale } from '../contracts/types';
import { fakeClient, result } from '../test/fixtures';
import { renderIn } from '../test/render';
import type { LookupOption } from '../widgets/types';
import { FormRenderer } from './FormRenderer';
import type { FormRendererProps } from './rendererTypes';
import type { ViewDefinition } from './viewDefinition';

// Spec Y82 (docs/specs/slice-2/payments.md): the *Record payment* form on the REAL payment.record-received
// contract. contracts/ui-metadata.json is generated from the C# command record (design rule 5), so these tests
// fail until the payments module is in the shipped distribution and the contracts are regenerated. What a person
// must get: the bank or cash account picked from its lookup (bank-account) and sent as the account number, the
// "Applies to" lines with the open item picked from its lookup (open-item), and an amount left empty on a line
// sent as null (the server then applies as much as is open), never "" or 0 (which it would refuse).

type Client = ReturnType<typeof fakeClient>;

// The exact text of the generated file, as GET /contracts sends it (tests run from web/).
const uiMetadataText = readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8');
const catalog = adaptCatalog(parseJsonExact(uiMetadataText));

function receive(): CommandMeta {
  const c = catalog.commands.find((x) => x.name === 'payment.record-received');
  if (!c) throw new Error('the real metadata has no command payment.record-received (regenerate contracts/ with payments installed)');
  return c;
}
function field(fields: FieldMeta[], name: string): FieldMeta {
  const f = fields.find((x) => x.name === name);
  if (!f) throw new Error(`no field ${name}; there are ${fields.map((x) => x.name).join(', ')}`);
  return f;
}

/** The designed payment form (spec Y82: view payment.receive). */
const receiveView: ViewDefinition = {
  id: 'payment.receive',
  version: 1,
  kind: 'form',
  title: { en: 'Record payment', et: 'Registreeri laekumine' },
  command: 'payment.record-received',
  preview: 'journal-lines',
  sections: [
    {
      id: 'header',
      columns: 2,
      fields: [{ field: 'customerId' }, { field: 'postingDate' }, { field: 'bankAccount' }, { field: 'amount' }, { field: 'currency' }, { field: 'reference' }],
    },
    { id: 'applications', title: { en: 'Applies to', et: 'Seotud dokumendid' }, columns: 1, fields: [{ field: 'applications' }] },
  ],
  fieldHints: {
    amount: { currencyField: 'currency' },
    'applications[].amount': { currencyField: 'currency' },
  },
};

const options: Record<string, LookupOption[]> = {
  customer: [{ id: 'cust-1', label: 'Acme OÜ', detail: '10000001' }],
  'bank-account': [
    { id: '1000', label: '1000', detail: 'Kassa' },
    { id: '1020', label: '1020', detail: 'Arvelduskontod' },
  ],
  'open-item': [
    { id: 'SI-1', label: 'SI-1', detail: 'Acme OÜ 434.00' },
    { id: 'SI-2', label: 'SI-2', detail: 'Acme OÜ 124.00' },
  ],
};

function lookupClient(): Client {
  const client = fakeClient();
  client.lookup.mockImplementation(async (entity, text) =>
    (options[entity] ?? []).filter((o) => `${o.label} ${o.detail ?? ''}`.toLowerCase().includes(text.toLowerCase())),
  );
  client.execute.mockResolvedValue(result({ status: 'committed', numbers: [{ series: 'PR', number: 'PR-1', preview: false }] }));
  return client;
}

function renderForm(props: Partial<Omit<FormRendererProps, 'client'>> = {}, locale: Locale = 'en') {
  const client = lookupClient();
  const utils = renderIn(
    <FormRenderer
      companyId="co-1"
      width={1280}
      currency="EUR"
      simulateDelay={0}
      command={receive()}
      view={receiveView}
      initialValues={{ customerId: { id: 'cust-1', label: 'Acme OÜ' }, postingDate: '2026-11-10', amount: '434' }}
      {...props}
      client={client}
    />,
    locale,
  );
  return { client, ...utils };
}

type User = ReturnType<typeof renderIn>['user'];

async function pick(user: User, combo: HTMLElement, text: string, option: RegExp) {
  await user.clear(combo);
  await user.type(combo, text);
  await user.click(await screen.findByRole('option', { name: option }));
}

describe('Y82 the real payment.record-received contract', () => {
  // Changed for #199 (spec ui-hints UH20, UH31): the generated metadata now says money ([Money("currency")] on the
  // record), for the amount and each application's amount; the designed view no longer has to.
  it('bankAccount is a reference to bank-account, customerId to customer, amount required money in the payment currency', () => {
    const fields = receive().fields;
    expect(field(fields, 'bankAccount')).toMatchObject({ type: 'reference', required: true, reference: { entity: 'bank-account' } });
    expect(field(fields, 'customerId')).toMatchObject({ type: 'reference', required: true, reference: { entity: 'customer' } });
    expect(field(fields, 'amount')).toMatchObject({ type: 'money', currencyField: 'currency', required: true });
    expect(field(fields, 'reference')).toMatchObject({ type: 'text', required: false, label: { en: 'Payment reference', et: 'Viitenumber' } });
  });

  it('applications are optional lines: the open item from the open-item lookup, the amount optional', () => {
    const applications = field(receive().fields, 'applications');
    expect(applications).toMatchObject({ type: 'lines', required: false, label: { en: 'Applies to', et: 'Seotud dokumendid' } });
    expect(field(applications.fields ?? [], 'documentNo')).toMatchObject({ type: 'reference', required: true, reference: { entity: 'open-item' } });
    expect(field(applications.fields ?? [], 'amount').required, 'a line without an amount applies as much as is open').toBe(false);
    expect(field(applications.fields ?? [], 'amount')).toMatchObject({ type: 'money', currencyField: 'currency' });
  });
});

describe('Y82 the Record payment form', () => {
  it('posts payment.record-received with the picked bank account and open item, and an empty line amount as null', async () => {
    // [SCENARIO] Y82 then Y11: 434.00 from Acme into 1020 applying SI-1, amount left out.
    const { user, client } = renderForm();
    await pick(user, screen.getByRole('combobox', { name: /^Bank or cash account/ }), '1020', /1020/);
    await user.click(screen.getByRole('button', { name: 'Add line' }));
    await pick(user, screen.getAllByRole('combobox', { name: /^Document no\./ })[0]!, 'SI-1', /SI-1/);
    await user.click(screen.getByRole('button', { name: 'Record received payment' }));

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    const [name, payload] = client.execute.mock.calls[0]!;
    expect(name).toBe('payment.record-received');
    expect(client.lookup).toHaveBeenCalledWith('bank-account', expect.any(String), 'co-1');
    expect(client.lookup).toHaveBeenCalledWith('open-item', expect.any(String), 'co-1');

    const body = JSON.parse(serializeCommand(receive(), payload)) as Record<string, unknown>;
    expect(body['customerId']).toBe('cust-1');
    expect(body['bankAccount'], 'the account is sent as its number, not as an option object').toBe('1020');
    expect(body['amount']).toBe(434);
    expect(body['currency'], 'the currency starts as the company currency').toBe('EUR');
    expect(body['applications']).toEqual([{ documentNo: 'SI-1', amount: null }]);
  });

  it('the live simulation runs the same command with the same bank account (simulate equals commit)', async () => {
    const { user, client } = renderForm();
    await pick(user, screen.getByRole('combobox', { name: /^Bank or cash account/ }), '1020', /1020/);
    await user.tab();

    await waitFor(() =>
      expect(
        client.simulate.mock.calls.some(([name, payload]) => name === 'payment.record-received' && payload['bankAccount'] === '1020'),
        'a simulate call must carry bankAccount "1020" as text',
      ).toBe(true),
    );
  });

  it('is in Estonian for an Estonian user', () => {
    renderForm({}, 'et');
    expect(screen.getByRole('combobox', { name: /^Panga- või kassakonto/ })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Registreeri laekumine' })).toBeInTheDocument();
    expect(screen.getAllByText('Seotud dokumendid').length).toBeGreaterThan(0);
  });
});
