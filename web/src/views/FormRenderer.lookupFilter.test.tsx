import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen, waitFor } from '@testing-library/react';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { CommandMeta, Locale } from '../contracts/types';
import { fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import type { LookupOption } from '../widgets/types';
import { FormRenderer } from './FormRenderer';
import type { FormRendererProps } from './rendererTypes';
import type { ViewDefinition } from './viewDefinition';

// Spec ui-polish U37, U38 (#267) on the REAL payment.record-received contract: the Applies to picker asks the open-item
// lookup with the payment's customer, so paying customer A never offers customer B's invoices; with no customer yet it
// asks nothing and says which field to fill in first.

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));

function receive(): CommandMeta {
  const c = catalog.commands.find((x) => x.name === 'payment.record-received');
  if (!c) throw new Error('the real metadata has no command payment.record-received');
  return c;
}

const receiveView: ViewDefinition = {
  id: 'payment.receive',
  version: 1,
  kind: 'form',
  title: { en: 'Record payment', et: 'Registreeri laekumine' },
  command: 'payment.record-received',
  sections: [
    { id: 'header', columns: 2, fields: [{ field: 'customerId' }, { field: 'postingDate' }, { field: 'bankAccount' }, { field: 'amount' }, { field: 'currency' }] },
    { id: 'applications', title: { en: 'Applies to', et: 'Seotud dokumendid' }, columns: 1, fields: [{ field: 'applications' }] },
  ],
  fieldHints: {
    amount: { currencyField: 'currency' },
    'applications[].documentNo': { lookupFilter: { partyId: '$customerId' } },
  },
};

/** Open items by party, as the server's filtered lookup would answer. */
const items: Record<string, LookupOption[]> = {
  'cust-1': [{ id: 'SI-1', label: 'SI-1', detail: 'Acme OÜ 434.00 EUR' }],
  'cust-2': [{ id: 'SI-3', label: 'SI-3', detail: 'Beta AS 124.00 EUR' }],
};

const customers: LookupOption[] = [
  { id: 'cust-1', label: 'Acme OÜ' },
  { id: 'cust-2', label: 'Beta AS' },
];

function renderForm(props: Partial<Omit<FormRendererProps, 'client'>> = {}, locale: Locale = 'en') {
  const client = fakeClient();
  client.lookup.mockImplementation(async (entity, text, _company, filters) => {
    if (entity === 'customer') return customers.filter((c) => c.label.toLowerCase().startsWith(text.toLowerCase()));
    if (entity === 'open-item') {
      const party = filters?.['partyId'];
      const all = party ? (items[party] ?? []) : Object.values(items).flat();
      return all.filter((o) => o.id.toLowerCase().startsWith(text.toLowerCase()));
    }
    return [];
  });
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

const openItemCalls = (client: ReturnType<typeof fakeClient>) => client.lookup.mock.calls.filter(([entity]) => entity === 'open-item');

describe('U37: the Applies to picker is scoped to the payment\'s customer', () => {
  it('asks the open-item lookup with partyId = the picked customer\'s id and offers only its items', async () => {
    const { user, client } = renderForm();
    await user.click(screen.getByRole('button', { name: 'Add line' }));
    await user.type(screen.getAllByRole('combobox', { name: /^Document no\./ })[0]!, 'SI');

    expect(await screen.findByRole('option', { name: /SI-1/ })).toBeInTheDocument();
    expect(screen.queryByRole('option', { name: /SI-3/ })).not.toBeInTheDocument();
    await waitFor(() => expect(openItemCalls(client).length).toBeGreaterThan(0));
    expect(openItemCalls(client).every(([, , company, filters]) => company === 'co-1' && filters?.['partyId'] === 'cust-1')).toBe(true);
  });

  it('after the customer changes, the next search asks with the new customer', async () => {
    const { user, client } = renderForm();
    const customer = screen.getByRole('combobox', { name: /^Customer/ });
    await user.clear(customer);
    await user.type(customer, 'Beta');
    await user.click(await screen.findByRole('option', { name: /Beta AS/ }));

    await user.click(screen.getByRole('button', { name: 'Add line' }));
    await user.type(screen.getAllByRole('combobox', { name: /^Document no\./ })[0]!, 'SI');

    expect(await screen.findByRole('option', { name: /SI-3/ })).toBeInTheDocument();
    expect(screen.queryByRole('option', { name: /SI-1/ })).not.toBeInTheDocument();
    const last = openItemCalls(client).at(-1);
    expect(last?.[3]).toEqual({ partyId: 'cust-2' });
  });

  it('a field without lookupFilter asks exactly as before (no filters argument)', async () => {
    const { user, client } = renderForm({ view: { ...receiveView, fieldHints: { amount: { currencyField: 'currency' } } } });
    await user.click(screen.getByRole('button', { name: 'Add line' }));
    await user.type(screen.getAllByRole('combobox', { name: /^Document no\./ })[0]!, 'SI');

    await screen.findByRole('option', { name: /SI-3/ });
    expect(openItemCalls(client).every((call) => call.length === 3 || call[3] === undefined)).toBe(true);
  });
});

describe('U38: no customer yet', () => {
  it('asks nothing and says to fill in Customer first', async () => {
    const { user, client } = renderForm({ initialValues: { postingDate: '2026-11-10', amount: '434' } });
    await user.click(screen.getByRole('button', { name: 'Add line' }));
    await user.type(screen.getAllByRole('combobox', { name: /^Document no\./ })[0]!, 'SI');

    expect(await screen.findByText('Fill in Customer first.')).toBeInTheDocument();
    expect(screen.queryByRole('option', { name: /SI-/ })).not.toBeInTheDocument();
    expect(openItemCalls(client)).toHaveLength(0);
  });

  it('in Estonian', async () => {
    const { user } = renderForm({ initialValues: { postingDate: '2026-11-10', amount: '434' } }, 'et');
    await user.click(screen.getByRole('button', { name: 'Lisa rida' }));
    await user.type(screen.getAllByRole('combobox', { name: /^Dokumendi nr/ })[0]!, 'SI');

    expect(await screen.findByText('Täida kõigepealt väli Klient.')).toBeInTheDocument();
  });
});
