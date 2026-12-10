import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { act, screen, waitFor } from '@testing-library/react';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { CommandMeta, Locale } from '../contracts/types';
import { fakeClient, result } from '../test/fixtures';
import { renderIn } from '../test/render';
import { FormRenderer } from './FormRenderer';
import type { ViewDefinition } from './viewDefinition';

// Spec docs/specs/vat-from-item.md T31: a sales invoice line left without a tax category is defaulted by the server
// (the product group's default, switched by the customer's VAT treatment). The form sends nothing for the empty field
// and shows the category the live simulation chose as the field's placeholder, so the person sees what will be posted
// before posting. The browser computes nothing (ADR 0004 §4): it reads the simulated sales.invoice-posted event.

type Client = ReturnType<typeof fakeClient>;

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));
const salesPostInvoice = (): CommandMeta => {
  const c = catalog.commands.find((x) => x.name === 'sales.post-invoice');
  if (!c) throw new Error('the real metadata has no command sales.post-invoice');
  return c;
};

const invoiceView: ViewDefinition = {
  id: 'sales.invoice',
  version: 1,
  kind: 'form',
  title: { en: 'New sales invoice', et: 'Uus müügiarve' },
  command: 'sales.post-invoice',
  preview: 'journal-lines',
  sections: [
    { id: 'header', columns: 2, fields: [{ field: 'customerId' }, { field: 'postingDate' }, { field: 'currency' }] },
    { id: 'lines', columns: 1, fields: [{ field: 'lines' }] },
  ],
  fieldHints: {
    'lines[].unitPrice': { currencyField: 'currency' },
    'lines[].taxCategory': { defaultFrom: { event: 'sales.invoice-posted', field: 'lines[].taxCategory' } },
  },
};

/** Two lines: the first leaves its category to the server, the second names REDUCED-9. */
const values = {
  customerId: { id: 'cust-n', label: 'Nordic Design AB' },
  postingDate: '2026-11-05',
  currency: 'EUR',
  lines: [
    { description: 'Consulting', quantity: '3', unitPrice: '100.00', productGroup: 'SERVICES' },
    { description: 'Books', quantity: '1', unitPrice: '50.00', productGroup: 'GOODS', taxCategory: 'REDUCED-9' },
  ],
};

const simulatedInvoice = () =>
  result({
    status: 'simulated',
    events: [{ type: 'sales.invoice-posted', data: { net: '350.00', tax: '4.50', total: '354.50', lines: [{ taxCategory: 'EU-SERVICES' }, { taxCategory: 'REDUCED-9' }] } }],
    journalLines: [],
  });

const settle = () => act(() => new Promise<void>((r) => setTimeout(r, 30)));

function render(client: Client, locale: Locale = 'en') {
  return renderIn(
    <FormRenderer companyId="co-1" width={1280} currency="EUR" simulateDelay={0} command={salesPostInvoice()} view={invoiceView} initialValues={values} client={client} simulateOnOpen />,
    locale,
  );
}

const taxCategoryInputs = () => screen.getAllByLabelText(/^(Tax category|Maksukategooria)/);

describe('the line tax category shows the simulated default (T31)', () => {
  it('an empty tax category shows the category the simulation chose as its placeholder', async () => {
    const client = fakeClient();
    client.simulate.mockResolvedValue(simulatedInvoice());
    render(client);
    await settle();

    await waitFor(() => expect(taxCategoryInputs()[0]).toHaveAttribute('placeholder', expect.stringContaining('EU-SERVICES')));
    expect(taxCategoryInputs()[0]!.getAttribute('placeholder')).toMatch(/^Default/);
    expect(taxCategoryInputs()[0]).toHaveValue('');
  });

  it('in Estonian the placeholder reads "Vaikimisi"', async () => {
    const client = fakeClient();
    client.simulate.mockResolvedValue(simulatedInvoice());
    render(client, 'et');
    await settle();

    await waitFor(() => expect(taxCategoryInputs()[0]).toHaveAttribute('placeholder', expect.stringMatching(/^Vaikimisi.*EU-SERVICES/)));
  });

  it('the live simulation runs without the optional category and sends none for the empty line', async () => {
    // [SCENARIO] T29/T31: the field is optional, so the form does not wait for it; the server decides the default.
    const client = fakeClient();
    client.simulate.mockResolvedValue(simulatedInvoice());
    render(client);
    await settle();

    await waitFor(() => expect(client.simulate).toHaveBeenCalled());
    const [, payload] = client.simulate.mock.calls.at(-1)!;
    const lines = (payload as { lines: Array<Record<string, unknown>> }).lines;
    expect(lines[0]!['taxCategory'] ?? null).toBeNull();
    expect(lines[1]!['taxCategory']).toBe('REDUCED-9');
  });

  it('a line that names its category shows no default placeholder', async () => {
    const client = fakeClient();
    client.simulate.mockResolvedValue(simulatedInvoice());
    render(client);
    await settle();

    await waitFor(() => expect(taxCategoryInputs()[0]).toHaveAttribute('placeholder', expect.stringContaining('EU-SERVICES')));
    expect(taxCategoryInputs()[1]!.getAttribute('placeholder') ?? '').not.toMatch(/Default/);
  });
});
