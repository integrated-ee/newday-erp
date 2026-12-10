import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { act, screen, waitFor, within } from '@testing-library/react';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { CommandMeta, Locale } from '../contracts/types';
import { fakeClient, result, UUID } from '../test/fixtures';
import { renderIn } from '../test/render';
import { FormRenderer } from './FormRenderer';
import type { FormRendererProps } from './rendererTypes';
import { validateView, type ViewDefinition } from './viewDefinition';

// CRM spec R46/R49: the quote form on the REAL sales.create-quote contract. While the person types, the
// live simulation shows the quote's net, VAT and total, read from the simulated sales.quote-created event
// (the browser computes none of them, ADR 0004 §4). A quote posts nothing, so the preview has totals and
// no journal lines: the view asks for preview "totals". Saving runs sales.create-quote with a quote id
// the client drew once per intent.

type Client = ReturnType<typeof fakeClient>;

const uiMetadataText = readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8');
const catalog = adaptCatalog(parseJsonExact(uiMetadataText));

function createQuote(): CommandMeta {
  const c = catalog.commands.find((x) => x.name === 'sales.create-quote');
  if (!c) throw new Error('the real metadata has no command sales.create-quote');
  return c;
}

/** The quote form as the CRM module ships it (spec R46). */
const quoteView: ViewDefinition = {
  id: 'sales.quote',
  version: 1,
  kind: 'form',
  title: { en: 'New quote', et: 'Uus pakkumine' },
  command: 'sales.create-quote',
  // A preview of totals only: a quote has no journal lines (spec R27, R41).
  preview: 'totals' as unknown as ViewDefinition['preview'],
  fieldHints: { 'lines[].unitPrice': { currencyField: 'currency' } },
  totals: [
    { label: { en: 'Net', et: 'Neto' }, event: 'sales.quote-created', field: 'net' },
    { label: { en: 'VAT', et: 'Käibemaks' }, event: 'sales.quote-created', field: 'tax' },
    { label: { en: 'Total', et: 'Kokku' }, event: 'sales.quote-created', field: 'total' },
  ],
  sections: [
    { id: 'header', columns: 3, fields: [{ field: 'customerId' }, { field: 'quoteDate' }, { field: 'validUntil' }, { field: 'currency' }, { field: 'contactId' }, { field: 'reference' }] },
    { id: 'lines', title: { en: 'Quote lines', et: 'Pakkumise read' }, columns: 1, fields: [{ field: 'lines' }] },
  ],
};

/** Every required value, as a person would have filled them in. */
const quoteValues = {
  customerId: { id: 'cust-1', label: 'Acme OÜ' },
  quoteDate: '2026-11-05',
  validUntil: '2026-11-30',
  currency: 'EUR',
  lines: [
    { description: 'Consulting', quantity: '3', unitPrice: '100.00', productGroup: 'SERVICES', taxCategory: 'STANDARD' },
    { description: 'Travel', quantity: '1', unitPrice: '50.00', productGroup: 'SERVICES', taxCategory: 'STANDARD' },
  ],
};

const simulatedQuote = () =>
  result({ status: 'simulated', events: [{ type: 'sales.quote-created', data: { net: '350.00', tax: '84.00', total: '434.00' } }], journalLines: [] });

const settle = () => act(() => new Promise<void>((r) => setTimeout(r, 30)));

function renderQuote(client: Client, locale: Locale = 'en', extra: Partial<FormRendererProps> = {}) {
  return renderIn(
    <FormRenderer companyId="co-1" width={1280} currency="EUR" simulateDelay={0} command={createQuote()} view={quoteView} initialValues={quoteValues} client={client} simulateOnOpen {...extra} />,
    locale,
  );
}

const preview = () => screen.getByRole('complementary', { name: /Simulation|Simulatsioon/ });

describe('the quote form view', () => {
  it('is valid against the real contracts, with a totals-only preview', () => {
    expect(validateView(quoteView, catalog)).toEqual([]);
  });

  it('a totals preview on a grid view is refused', () => {
    const grid = { id: 'sales.quote-list', version: 1, kind: 'grid', title: { en: 'Quotes', et: 'Pakkumised' }, query: 'sales.quote-list', preview: 'totals' };
    expect(validateView(grid, catalog).map((i) => i.path)).toContain('preview');
  });

  it('an unknown preview kind is still refused', () => {
    expect(validateView({ ...quoteView, preview: 'pdf' }, catalog)).toContainEqual(expect.objectContaining({ code: 'view.invalid-shape', path: 'preview' }));
  });
});

describe('FormRenderer on the real sales.create-quote: live totals (R49)', () => {
  it('simulates sales.create-quote with the lines and shows net, VAT and total from the event', async () => {
    const client = fakeClient();
    client.simulate.mockResolvedValue(simulatedQuote());
    renderQuote(client);

    await waitFor(() => expect(client.simulate).toHaveBeenCalled());
    await settle();
    const [name, payload] = client.simulate.mock.calls.at(-1)!;
    expect(name).toBe('sales.create-quote');
    expect((payload['lines'] as unknown[]).length).toBe(2);
    expect(payload['quoteId'], 'the simulated quote has the id the save will use').toMatch(UUID);

    const aside = preview();
    expect(within(aside).getByText('Net (EUR)')).toBeInTheDocument();
    expect(within(aside).getByText('VAT (EUR)')).toBeInTheDocument();
    expect(within(aside).getByText('Total (EUR)')).toBeInTheDocument();
    expect(within(aside).getByText('350.00')).toBeInTheDocument();
    expect(within(aside).getByText('84.00')).toBeInTheDocument();
    expect(within(aside).getByText('434.00')).toBeInTheDocument();
  });

  it('shows no journal lines: a quote posts nothing', async () => {
    const client = fakeClient();
    client.simulate.mockResolvedValue(simulatedQuote());
    renderQuote(client);

    await waitFor(() => expect(client.simulate).toHaveBeenCalled());
    await settle();
    const aside = preview();
    expect(within(aside).queryByRole('table'), 'a quote preview has no journal table').not.toBeInTheDocument();
    expect(within(aside).queryByText(/Account|Konto/)).not.toBeInTheDocument();
  });

  it('Estonian: "Kokku (EUR)" and "434,00"', async () => {
    const client = fakeClient();
    client.simulate.mockResolvedValue(simulatedQuote());
    renderQuote(client, 'et');

    await waitFor(() => expect(client.simulate).toHaveBeenCalled());
    await settle();
    expect(within(preview()).getByText('Kokku (EUR)')).toBeInTheDocument();
    expect(within(preview()).getByText('434,00')).toBeInTheDocument();
  });

  it('simulating never executes; saving runs sales.create-quote once with the same quote id', async () => {
    const client = fakeClient();
    client.simulate.mockResolvedValue(simulatedQuote());
    client.execute.mockResolvedValue(result({ status: 'committed' }));
    const { user } = renderQuote(client);
    await waitFor(() => expect(client.simulate).toHaveBeenCalled());
    await settle();
    expect(client.execute).not.toHaveBeenCalled();

    await user.click(screen.getByRole('button', { name: 'New quote' }));

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    const [name, payload] = client.execute.mock.calls[0]!;
    expect(name).toBe('sales.create-quote');
    expect(payload['quoteId']).toMatch(UUID);
    expect(payload['quoteId']).toBe(client.simulate.mock.calls.at(-1)![1]['quoteId']);
    expect(payload['customerId'], 'the customer is sent as its id').toBe('cust-1');
  });
});
