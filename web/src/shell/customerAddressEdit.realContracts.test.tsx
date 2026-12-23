import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen, waitFor } from '@testing-library/react';
import { createMemoryRouter, RouterProvider } from 'react-router';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { Company } from '../api/client';
import { serializeCommand } from '../api/serialize';
import type { AuthUser } from '../auth/auth';
import type { RecordData } from '../contracts/types';
import { fakeClient, result } from '../test/fixtures';
import { renderIn } from '../test/render';
import type { ViewDefinition } from '../views/viewDefinition';
import { RecordActionPage, RecordPage } from './pages';
import type { Session } from './session';

// Spec docs/specs/invoice-logo-and-address.md BA30 (#503) on the REAL generated contracts and the shipped views: Edit on a
// customer opens with the current address, the second line and the region among it; emptying Region sends null, which
// clears it, and the record then shows none.

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('./session', () => ({ useSession: () => session.value }));

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));
const update = catalog.commands.find((c) => c.name === 'customer.update')!;
const company: Company = { id: '0d000000-0000-4000-8000-0000000000c1', name: 'Demo Ltd', baseCurrency: 'EUR', timeZone: 'UTC' };

/** The views the sales module serves (GET /views): the JSON literals in its C# source. */
const views = readFileSync(resolve(process.cwd(), '../src/NewDay.Modules.Sales/SalesViews.cs'), 'utf-8')
  .split('"""')
  .filter((_, i) => i % 2 === 1)
  .map((text) => JSON.parse(text) as ViewDefinition);

const C = '00000000-0000-4000-8000-00000000c0c1';
const stream = `sales.customer/${company.id}:${C}`;

/** Customer C with every address value, as GET /records/customer/{id} returns it. */
const customerC: RecordData = {
  id: C,
  entity: 'customer',
  stream,
  version: 3,
  values: {
    id: C,
    number: 'C-0001',
    name: 'Acme Ltd',
    registrationNumber: '10000001',
    vatNumber: null,
    postingGroup: 'DOMESTIC',
    paymentTermsDays: '14',
    balance: '0.00',
    vatTreatment: 'domestic',
    blocked: 'false',
    address: 'Main street 5',
    street2: 'Unit B',
    postalCode: '10117',
    city: 'Riverside, Hill Parish',
    region: 'North County',
    countryCode: 'XX',
  },
};

/** The customer's page, and a server that applies customer.update as the kernel does: left out keeps a value, null clears it. */
function given() {
  let record = customerC;
  const sent: Record<string, unknown>[] = [];
  const client = fakeClient();
  client.getRecord.mockImplementation(async () => record);
  client.execute.mockImplementation(async (name, payload) => {
    expect(name).toBe('customer.update');
    const body = JSON.parse(serializeCommand(update, payload)) as Record<string, unknown>;
    sent.push(body);
    const changed = Object.fromEntries(Object.entries(body).filter(([member]) => Object.hasOwn(record.values, member)));
    record = { ...record, version: record.version + 1, values: { ...record.values, ...changed } };
    return result({ status: 'committed', events: [{ type: 'customer.updated', stream, data: {} }] });
  });
  auth.user = { id: 'u1', name: 'Dev', email: 'dev@dev', tenant: 'dev', scopes: [], accessToken: 'dev:dev@dev' };
  session.value = { client, catalog, views, companies: [company], company, switchCompany: () => {}, commandLabel: (name) => name };
  const router = createMemoryRouter(
    [
      { path: '/records/:entity/:id', element: <RecordPage /> },
      { path: '/records/:entity/:id/do/:command', element: <RecordActionPage /> },
    ],
    { initialEntries: [`/records/customer/${C}`] },
  );
  return { sent, router, ...renderIn(<RouterProvider router={router} />, 'en') };
}

/** What the record shows for a field. */
function shown(label: string): string | undefined {
  const term = screen.getAllByRole('term').find((t) => t.textContent?.trim() === label);
  expect(term, `the record must show "${label}"`).toBeDefined();
  return term!.nextElementSibling?.textContent?.trim();
}

const ADDRESS = { Address: 'Main street 5', 'Address line 2': 'Unit B', 'Postal code': '10117', City: 'Riverside, Hill Parish', Region: 'North County', Country: 'XX' };

it('BA30 Edit opens with the current address; an emptied Region is sent as null and the record shows none', async () => {
  const { user, sent, router } = given();
  await screen.findByRole('heading', { level: 1, name: /Acme Ltd/ });
  for (const [label, value] of Object.entries(ADDRESS)) expect(shown(label), label).toBe(value);

  await user.click(screen.getByRole('button', { name: 'Edit' }));
  await screen.findByRole('heading', { name: 'Change customer' });
  for (const [label, value] of Object.entries(ADDRESS)) expect(screen.getByRole(label === 'Country' ? 'combobox' : 'textbox', { name: label }), label).toHaveValue(value);

  await user.clear(screen.getByRole('textbox', { name: 'Region' }));
  await user.click(screen.getByRole('button', { name: 'Change customer' }));

  await waitFor(() => expect(sent).toHaveLength(1));
  expect(sent[0]).toMatchObject({ customerId: C, address: 'Main street 5', street2: 'Unit B', postalCode: '10117', city: 'Riverside, Hill Parish', region: null, countryCode: 'XX' });
  await waitFor(() => expect(router.state.location.pathname).toBe(`/records/customer/${C}`));
  await waitFor(() => expect(shown('Region')).toBe('—'));
  expect(shown('Address line 2')).toBe('Unit B');
});
