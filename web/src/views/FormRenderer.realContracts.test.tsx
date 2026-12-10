import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen, waitFor } from '@testing-library/react';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { CommandMeta, Locale, TypedError } from '../contracts/types';
import { compareDecimals } from '../format/decimal';
import { fakeClient, refused, result, UUID } from '../test/fixtures';
import { renderIn } from '../test/render';
import type { LookupOption } from '../widgets/types';
import { FormRenderer } from './FormRenderer';
import type { FormRendererProps } from './rendererTypes';
import type { ViewDefinition } from './viewDefinition';

// The forms on the REAL customer and sales contracts (#207, delta spec "View field hints"). The generated
// metadata has product group, tax category and posting group as plain text codes and the unit price as a
// plain decimal; the designed views add the hints. What a person must get: pickers for the codes (a
// person cannot guess "SERVICES" or "STANDARD"), the code itself sent to the server (the contract
// expects text, not an object), a unit price that reads as money in the invoice's currency, the currency
// already set to the company's, and a new customer id that keeps a retry from creating two customers.

type Client = ReturnType<typeof fakeClient>;
type User = ReturnType<typeof renderIn>['user'];

// The exact text of the generated file, as GET /contracts sends it (tests run from web/).
const uiMetadataText = readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8');
const catalog = adaptCatalog(parseJsonExact(uiMetadataText));
function command(name: string): CommandMeta {
  const c = catalog.commands.find((x) => x.name === name);
  if (!c) throw new Error(`the real metadata has no command ${name}`);
  return c;
}
const salesPostInvoice = command('sales.post-invoice');
const customerCreate = command('customer.create');

/** The designed sales invoice (delta spec, "Views"). */
const invoiceView: ViewDefinition = {
  id: 'sales.invoice',
  version: 1,
  kind: 'form',
  title: { en: 'New sales invoice', et: 'Uus müügiarve' },
  command: 'sales.post-invoice',
  preview: 'journal-lines',
  sections: [
    { id: 'header', columns: 2, fields: [{ field: 'customerId' }, { field: 'postingDate' }, { field: 'currency' }, { field: 'reference' }] },
    { id: 'lines', title: { en: 'Invoice lines', et: 'Arve read' }, columns: 1, fields: [{ field: 'lines' }] },
  ],
  fieldHints: {
    'lines[].productGroup': { lookup: 'product-posting-group' },
    'lines[].taxCategory': { lookup: 'tax-category' },
    'lines[].unitPrice': { currencyField: 'currency' },
  },
  totals: [
    { label: { en: 'Net', et: 'Neto' }, event: 'sales.invoice-posted', field: 'net' },
    { label: { en: 'VAT', et: 'KM' }, event: 'sales.invoice-posted', field: 'tax' },
    { label: { en: 'Total', et: 'Kokku' }, event: 'sales.invoice-posted', field: 'total' },
  ],
};

/** The same layout without a preview, so nothing but the form itself can show a currency code. */
const invoiceViewNoPreview: ViewDefinition = { ...invoiceView, id: 'sales.invoice.plain' };
delete invoiceViewNoPreview.preview;
delete invoiceViewNoPreview.totals;

const customerView: ViewDefinition = {
  id: 'customer.create',
  version: 1,
  kind: 'form',
  title: { en: 'Create customer', et: 'Loo klient' },
  command: 'customer.create',
  fieldHints: { postingGroup: { lookup: 'customer-posting-group' } },
};

const options: Record<string, LookupOption[]> = {
  customer: [{ id: 'cust-1', label: 'Põhja Puit OÜ', detail: '12345678' }],
  'customer-posting-group': [
    { id: 'DOMESTIC', label: 'DOMESTIC', detail: 'Kodumaised kliendid' },
    { id: 'EU', label: 'EU', detail: 'Kliendid teistes EL-i liikmesriikides' },
    { id: 'FOREIGN', label: 'FOREIGN', detail: 'Kliendid väljaspool EL-i' },
  ],
  'product-posting-group': [
    { id: 'SERVICES', label: 'SERVICES', detail: 'Teenused' },
    { id: 'GOODS', label: 'GOODS', detail: 'Kaubad' },
  ],
  'tax-category': [
    { id: 'STANDARD', label: 'STANDARD', detail: 'Standardmäär' },
    { id: 'ACCOMMODATION', label: 'ACCOMMODATION', detail: 'Majutusteenus' },
    { id: 'REDUCED-9', label: 'REDUCED-9', detail: 'Vähendatud määr 9%' },
    { id: 'ZERO', label: 'ZERO', detail: 'Maksumäär 0%' },
  ],
};

function lookupClient(): Client {
  const client = fakeClient();
  client.lookup.mockImplementation(async (entity, text) =>
    (options[entity] ?? []).filter((o) => `${o.label} ${o.detail ?? ''}`.toLowerCase().includes(text.toLowerCase())),
  );
  return client;
}

function renderForm(props: Partial<Omit<FormRendererProps, 'client'>> & { command: CommandMeta; client?: Client }, locale: Locale = 'en') {
  const client = props.client ?? lookupClient();
  const utils = renderIn(<FormRenderer companyId="co-1" width={1280} currency="EUR" simulateDelay={0} {...props} client={client} />, locale);
  return { client, ...utils };
}

/** Everything but the codes of the line, ready to post once they are picked. */
const invoiceValues = {
  customerId: { id: 'cust-1', label: 'Põhja Puit OÜ' },
  postingDate: '2026-11-05',
  lines: [{ description: 'Consulting', quantity: '3', unitPrice: '100' }],
};

const firstLine = (field: RegExp) => screen.getAllByRole('combobox', { name: field })[0]!;

async function pick(user: User, combo: HTMLElement, text: string, option: RegExp) {
  await user.clear(combo);
  await user.type(combo, text);
  await user.click(await screen.findByRole('option', { name: option }));
}

async function pickLineCodes(user: User) {
  await pick(user, firstLine(/^Product posting group/), 'SERV', /SERVICES/);
  await pick(user, firstLine(/^Tax category/), 'STAN', /STANDARD/);
}

const post = (user: User, name = 'Post sales invoice') => user.click(screen.getByRole('button', { name }));
const linesOf = (payload: Record<string, unknown>) => payload['lines'] as Record<string, unknown>[];

describe('FormRenderer on the real sales.post-invoice: product group and tax category are pickers', () => {
  it('both are comboboxes that search their lookup (product-posting-group, tax-category) in the company', async () => {
    const { user, client } = renderForm({ command: salesPostInvoice, view: invoiceView, initialValues: invoiceValues });
    expect(firstLine(/^Product posting group/), 'the product group must be a picker').toBeInTheDocument();
    expect(firstLine(/^Tax category/), 'the tax category must be a picker').toBeInTheDocument();

    await pickLineCodes(user);

    expect(client.lookup).toHaveBeenCalledWith('product-posting-group', expect.any(String), 'co-1');
    expect(client.lookup).toHaveBeenCalledWith('tax-category', expect.any(String), 'co-1');
    expect(client.lookup.mock.calls.every(([entity]) => entity !== 'productGroup' && entity !== 'taxCategory')).toBe(true);
  });

  it('picking sends the code as the text the contract expects: productGroup "SERVICES", taxCategory "STANDARD"', async () => {
    // [SCENARIO] The server's contract has productGroup and taxCategory as strings. The HTTP layer
    // serializes by the generated metadata (text), so a picked option object would reach the server as
    // an object and be refused. Only the option's id may leave the form.
    const client = lookupClient();
    client.execute.mockResolvedValue(result({ status: 'committed', numbers: [{ series: 'SI', number: 'SI-1', preview: false }] }));
    const { user } = renderForm({ command: salesPostInvoice, view: invoiceView, initialValues: invoiceValues, client });
    await pickLineCodes(user);
    await post(user);

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    const [name, payload] = client.execute.mock.calls[0]!;
    expect(name).toBe('sales.post-invoice');
    expect(linesOf(payload)[0]!['productGroup'], 'the product group must be sent as its code').toBe('SERVICES');
    expect(linesOf(payload)[0]!['taxCategory'], 'the tax category must be sent as its code').toBe('STANDARD');
  });

  it('the live simulate gets the codes as text too', async () => {
    // Simulate runs the same command as commit (design rule 3); it must get the same payload shape.
    const { user, client } = renderForm({ command: salesPostInvoice, view: invoiceView, initialValues: invoiceValues });
    await pickLineCodes(user);
    await user.click(screen.getAllByLabelText(/Description/)[0]!);
    await user.tab();
    await waitFor(() =>
      expect(
        client.simulate.mock.calls.some(([, payload]) => linesOf(payload)?.[0]?.['taxCategory'] === 'STANDARD'),
        'a simulate call must carry taxCategory "STANDARD"',
      ).toBe(true),
    );
    for (const [, payload] of client.simulate.mock.calls) {
      for (const line of linesOf(payload) ?? []) {
        expect(typeof (line['productGroup'] ?? ''), 'no simulate may send a code as an object').toBe('string');
        expect(typeof (line['taxCategory'] ?? ''), 'no simulate may send a code as an object').toBe('string');
      }
    }
  });
});

describe('FormRenderer on the real sales.post-invoice: the unit price is money in the invoice currency', () => {
  it('Currency starts as the company currency and is sent', async () => {
    // [SCENARIO] With the hint, currency is the currency of a money field, so it takes part in the rule
    // "currency defaults to the company's base currency" (#120 edge 1): a person posting in EUR types nothing.
    const client = lookupClient();
    const { user } = renderForm({ command: salesPostInvoice, view: invoiceView, initialValues: invoiceValues, client });
    expect(screen.getByRole('textbox', { name: /^Currency/ })).toHaveValue('EUR');
    await pickLineCodes(user);
    await post(user);
    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    expect(client.execute.mock.calls[0]![1]['currency']).toBe('EUR');
  });

  it('a unit price of 100 shows as 100.00, and the currency EUR is shown once', () => {
    // Money pads to 2 decimals; the decimal's scale 6 must not show "100.000000". The currency is shown
    // once (as an adornment or in the column header), never inside the amount.
    renderForm({ command: salesPostInvoice, view: invoiceViewNoPreview, initialValues: invoiceValues });
    const unitPrice = screen.getAllByLabelText(/Unit price/)[0]!;
    expect(unitPrice, 'money must pad to two decimals').toHaveValue('100.00');
    const shown = document.body.textContent?.match(/EUR/g) ?? [];
    expect(shown, 'EUR must be shown exactly once for one line').toHaveLength(1);
  });

  it('a typed price keeps every decimal (money never rounds) and is sent exactly', async () => {
    const client = lookupClient();
    const { user } = renderForm({
      command: salesPostInvoice,
      view: invoiceView,
      initialValues: { ...invoiceValues, lines: [{ description: 'Consulting', quantity: '3', unitPrice: '' }] },
      client,
    });
    const unitPrice = screen.getAllByLabelText(/Unit price/)[0]!;
    await user.click(unitPrice);
    await user.type(unitPrice, '12.345');
    await user.tab();
    expect(unitPrice, 'three decimals typed must stay three decimals').toHaveValue('12.345');
    await pickLineCodes(user);
    await post(user);
    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    const sent = String(linesOf(client.execute.mock.calls[0]![1])[0]!['unitPrice']);
    expect(compareDecimals(sent, '12.345'), `unit price sent as ${sent} must equal 12.345`).toBe(0);
  });

  it('the quantity stays a plain number: 3 reads "3", not "3.000000"', () => {
    renderForm({ command: salesPostInvoice, view: invoiceView, initialValues: invoiceValues });
    expect(screen.getAllByLabelText(/Quantity/)[0]).toHaveValue('3');
  });

  // Changed for #199 (spec ui-hints UH30, UH31): the contract itself says the unit price is money, so the generated
  // form shows it as money too. The intent stays: no rule hidden in the renderer, the form shows what the contract says.
  it('without the view the metadata alone applies: the unit price is money (100.00), as the contract says', () => {
    renderForm({ command: salesPostInvoice, initialValues: invoiceValues });
    expect(screen.getAllByLabelText(/Unit price/)[0]).toHaveValue('100.00');
  });
});

describe('FormRenderer on the real contracts WITHOUT view fieldHints: pickers come from the metadata', () => {
  // [SCENARIO] Slice-1 polish: the generated metadata carries `reference` on every field a person picks,
  // and the designed views drop their `lookup` hints. Any form on these commands - the generated one
  // included - must still offer pickers; a person cannot type "SERVICES", "STANDARD", a customer's uuid
  // or an invoice number from memory.
  const salesPostCreditMemo = command('sales.post-credit-memo');

  it('sales.post-invoice: Customer, Product posting group and Tax category are pickers', () => {
    renderForm({ command: salesPostInvoice, initialValues: invoiceValues });
    expect(screen.getByRole('combobox', { name: /^Customer/ }), 'the customer must be a picker').toBeInTheDocument();
    expect(firstLine(/^Product posting group/), 'the product group must be a picker').toBeInTheDocument();
    expect(firstLine(/^Tax category/), 'the tax category must be a picker').toBeInTheDocument();
  });

  it('sales.post-invoice: the line codes search their own lookups and are sent as text codes', async () => {
    const client = lookupClient();
    client.execute.mockResolvedValue(result({ status: 'committed', numbers: [{ series: 'SI', number: 'SI-1', preview: false }] }));
    const { user } = renderForm({ command: salesPostInvoice, initialValues: invoiceValues, client });
    await pickLineCodes(user);
    expect(client.lookup).toHaveBeenCalledWith('product-posting-group', expect.any(String), 'co-1');
    expect(client.lookup).toHaveBeenCalledWith('tax-category', expect.any(String), 'co-1');
    await post(user);
    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    const line = linesOf(client.execute.mock.calls[0]![1])[0]!;
    expect(line['productGroup'], 'the product group must be sent as its code').toBe('SERVICES');
    expect(line['taxCategory'], 'the tax category must be sent as its code').toBe('STANDARD');
  });

  it('customer.create: the posting group is a picker of customer-posting-group, the new id is never shown', async () => {
    const { user, client } = renderForm({ command: customerCreate });
    const combo = screen.getByRole('combobox', { name: /^Posting group/ });
    await pick(user, combo, 'DOM', /DOMESTIC/);
    expect(client.lookup).toHaveBeenCalledWith('customer-posting-group', expect.any(String), 'co-1');
    expect(screen.queryByRole('combobox', { name: /^Customer/ }), 'the new id is not a customer to pick').not.toBeInTheDocument();
  });

  it('sales.post-credit-memo: the invoice number is a picker of sales-invoice', () => {
    renderForm({ command: salesPostCreditMemo });
    expect(screen.getByRole('combobox', { name: /^Invoice no\./ }), 'the invoice to credit must be a picker').toBeInTheDocument();
  });
});

describe('FormRenderer on the real customer.create: the new customer id', () => {
  const postingGroupRefused: TypedError = {
    code: 'customer.posting-group-not-found',
    message: 'There is no customer posting group XYZ.',
    field: 'postingGroup',
    rule: null,
    suggestion: null,
  };

  async function fill(user: User, name: string) {
    await user.type(screen.getByRole('textbox', { name: /^Name/ }), name);
    await pick(user, screen.getByRole('combobox', { name: /^Posting group/ }), 'DOM', /DOMESTIC/);
  }
  const create = (user: User) => user.click(screen.getByRole('button', { name: 'Create customer' }));
  const sent = (client: Client, call: number) => client.execute.mock.calls[call]![1];

  it('the customer id is never shown; the posting group is a picker of customer-posting-group sent as its code', async () => {
    const client = lookupClient();
    const { user } = renderForm({ command: customerCreate, view: customerView, client });
    expect(screen.queryByRole('combobox', { name: /^Customer/ }), 'the new id is not a customer to pick').not.toBeInTheDocument();
    expect(screen.queryByRole('textbox', { name: /^Customer/ }), 'a person never types the new id').not.toBeInTheDocument();
    await fill(user, 'Saare Kala OÜ');
    expect(client.lookup).toHaveBeenCalledWith('customer-posting-group', expect.any(String), 'co-1');
    await create(user);
    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    expect(client.execute.mock.calls[0]![0]).toBe('customer.create');
    expect(sent(client, 0)['name']).toBe('Saare Kala OÜ');
    expect(sent(client, 0)['postingGroup'], 'the posting group must be sent as its code').toBe('DOMESTIC');
  });

  it('sends a fresh UUID customerId; the same one on a retry after a refusal; a new one after a commit', async () => {
    // [SCENARIO] The server creates the customer under the id the client sends and refuses a reused one
    // (customer.exists). A retry of the same intent must reuse it - a double submit or fix-and-resend
    // must never create two customers - and a new entry must draw a new one, like commandId.
    const client = lookupClient();
    client.execute
      .mockResolvedValueOnce(refused(postingGroupRefused))
      .mockResolvedValueOnce(result({ status: 'committed' }))
      .mockResolvedValueOnce(result({ status: 'committed' }));
    const { user } = renderForm({ command: customerCreate, view: customerView, client });

    await fill(user, 'Saare Kala OÜ');
    await create(user);
    await screen.findByText('There is no customer posting group XYZ.');
    await create(user);
    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(2));
    const first = sent(client, 0)['customerId'];
    expect(first, 'customerId must be a UUID the client generated').toMatch(UUID);
    expect(sent(client, 1)['customerId'], 'a retry of the same intent must reuse the customer id').toBe(first);

    await user.click(await screen.findByRole('button', { name: 'Start a new one' }));
    await fill(user, 'Lõuna Kala OÜ');
    await create(user);
    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(3));
    const third = sent(client, 2)['customerId'];
    expect(third).toMatch(UUID);
    expect(third, 'a new customer must get a new id').not.toBe(first);
  });
});
