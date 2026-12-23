import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { ApiClient, Company } from '../api/client';
import { ApiError } from '../api/http';
import { DEV_USERS } from '../auth/devUsers';
import { fakeClient, result } from '../test/fixtures';
import { renderIn } from '../test/render';
import { SessionProvider, useSession } from './session';

// #698: a tenant with no company is a normal state, not a load failure. GET /views, /contracts and /companies answer
// 200 and the company list is empty. Scenarios (from the issue):
//   - an administrator (whose roles allow company.create) sees the first-company form (company.create) and no error;
//   - a person who may not create a company is told there is no company yet and that an administrator must create one;
//   - GET /companies fails: today's "Could not load the application data." and "Try again".
// Implied by "offer to create the first one": once the form's company.create commits, the app opens with that company.
//
// Who may create a company: company.create needs `setup.admin` (its scopes in the metadata). With no company there is
// no company to ask GET /me/commands about, so both signals agree here: the administrator's token has setup.admin and
// /me/commands lists company.create; the accountant's has neither.

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));
const LOAD_FAILED = 'Could not load the application data.';
const TRY_AGAIN = 'Try again';

const devUser = (email: string) => {
  const u = DEV_USERS.find((x) => x.email === email);
  if (!u) throw new Error(`no dev user ${email}`);
  return { id: `p-${email}`, name: u.name, email: u.email, tenant: 'dev', scopes: [...u.scopes], accessToken: `dev:${u.email}` };
};

const state: {
  client: ReturnType<typeof fakeClient> & { getMyCommands: ReturnType<typeof vi.fn<NonNullable<ApiClient['getMyCommands']>>> };
  user: ReturnType<typeof devUser>;
} = { client: undefined as never, user: devUser('admin@dev') };

vi.mock('../api/http', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../api/http')>()),
  HttpApiClient: vi.fn(function HttpApiClient() {
    return state.client;
  }),
}));
vi.mock('../auth/AuthProvider', () => ({
  useAuth: () => ({ service: { getUser: async () => null }, signInAgain: async () => {}, user: state.user }),
}));

function newClient(email: 'admin@dev' | 'accountant@dev') {
  state.user = devUser(email);
  const client = fakeClient();
  client.getContracts.mockResolvedValue(catalog);
  client.listCompanies.mockResolvedValue([]);
  const mine = email === 'admin@dev' ? ['company.create', 'currency.create', 'sales.post-invoice'] : ['sales.post-invoice', 'customer.create'];
  const getMyCommands = vi.fn<NonNullable<ApiClient['getMyCommands']>>(async () => mine);
  state.client = Object.assign(client, { getMyCommands });
  return state.client;
}

/** The app behind the session: shows the company it opened with. */
function Probe() {
  const session = useSession();
  return (
    <p data-testid="company">
      {session.company.id} {session.company.name}
    </p>
  );
}

function renderApp() {
  return renderIn(
    <MemoryRouter initialEntries={['/']}>
      <SessionProvider apiBaseUrl="/api">
        <Probe />
      </SessionProvider>
    </MemoryRouter>,
  );
}

beforeEach(() => window.localStorage.clear());

describe('#698 a tenant with no company', () => {
  it('an administrator sees the first-company form (company.create) and no error', async () => {
    newClient('admin@dev');
    renderApp();

    expect(await screen.findByRole('button', { name: 'Create company' }, { timeout: 4000 })).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: /^Name/ })).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: /^Registration number/ })).toBeInTheDocument();
    expect(screen.queryByText(LOAD_FAILED)).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: TRY_AGAIN })).not.toBeInTheDocument();
    expect(screen.queryByTestId('company'), 'no company: the app behind the session has nothing to open').not.toBeInTheDocument();
  });

  it('a person who may not create a company is told there is none yet and that an administrator must create one', async () => {
    const client = newClient('accountant@dev');
    renderApp();

    await waitFor(() => expect(client.listCompanies).toHaveBeenCalled());
    expect((await screen.findAllByText(/\bno compan(y|ies)\b/i)).length).toBeGreaterThan(0);
    expect(screen.getAllByText(/administrator/i).length).toBeGreaterThan(0);
    expect(screen.queryByText(LOAD_FAILED)).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: TRY_AGAIN })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Create company' }), 'no form for a person who may not create a company').not.toBeInTheDocument();
    expect(client.execute).not.toHaveBeenCalled();
  });

  it('control: GET /companies fails, so today\'s message and "Try again", and no form', async () => {
    const client = newClient('admin@dev');
    client.listCompanies.mockRejectedValue(new ApiError('GET /companies failed (500).', 500));
    renderApp();

    expect(await screen.findByText(LOAD_FAILED)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: TRY_AGAIN })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Create company' })).not.toBeInTheDocument();
  });

  it('the administrator creates the first company and the app opens with it', async () => {
    const client = newClient('admin@dev');
    let created: Company | null = null;
    client.lookup.mockImplementation(async (entity) => (entity === 'country' ? [{ id: 'EE', label: 'EE' }] : []));
    client.execute.mockImplementation(async (name, payload) => {
      if (name !== 'company.create') throw new Error(`unexpected command ${name}`);
      const id = String(payload['companyId']);
      created = { id, name: String(payload['name']), baseCurrency: String(payload['baseCurrency']), registrationNumber: String(payload['registrationNo']) };
      client.listCompanies.mockResolvedValue([created]);
      return result({ status: 'committed', events: [{ type: 'company.created', stream: `setup.company/${id}`, data: { companyId: id, name: payload['name'] } }] });
    });
    const { user } = renderApp();

    await screen.findByRole('button', { name: 'Create company' }, { timeout: 4000 });
    await user.type(screen.getByRole('textbox', { name: /^Name/ }), 'Saare Kala OÜ');
    await user.type(screen.getByRole('textbox', { name: /^Registration number/ }), '16000001');
    await user.type(screen.getByRole('textbox', { name: /^Base currency(?! decimals)/ }), 'EUR');
    await user.type(screen.getByRole('combobox', { name: /^Country/ }), 'EE');
    await user.type(screen.getByRole('textbox', { name: /^Fiscal year start/ }), '2027-01-01');
    await user.click(screen.getByRole('button', { name: 'Create company' }));

    await waitFor(() => expect(client.execute.mock.calls.map(([name]) => name)).toEqual(['company.create']));
    expect(client.execute.mock.calls[0]![1]).toMatchObject({ name: 'Saare Kala OÜ', registrationNo: '16000001', baseCurrency: 'EUR', country: 'EE', fiscalYearStart: '2027-01-01' });
    const opened = await screen.findByTestId('company', undefined, { timeout: 4000 });
    expect(created).not.toBeNull();
    expect(opened.textContent).toBe(`${created!.id} Saare Kala OÜ`);
  });
});
