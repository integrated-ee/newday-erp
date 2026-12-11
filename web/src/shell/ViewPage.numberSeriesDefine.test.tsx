import { screen, waitFor } from '@testing-library/react';
import { createMemoryRouter, RouterProvider } from 'react-router';
import { MockServer } from '../../mock/handlers';
import { adaptCatalog } from '../api/adapt';
import type { AuthUser } from '../auth/auth';
import type { ContractCatalog, Locale } from '../contracts/types';
import { fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import type { ViewDefinition } from '../views/viewDefinition';
import { CommandPage, ViewPage } from './pages';
import type { Session } from './session';

// docs/specs/reservation-due-date-numbering-rules.md RDN105 and Model §4 "Number series setup" (decision 26, Villem
// 9 Dec 2026, #549), on the mock (the dev:mock app's GET /contracts, GET /views and GET /me/commands): the number series
// list (Setup → Number series, grid view number-series.list) offers "Define number series" / "Määra numbriseeria" when the
// session permits number-series.define; it opens the generated form of number-series.define, whose code field shows the
// code hint and whose last sequence field shows its hint; Simulate, then Execute, as every command form. A session without
// number-series.define sees no such action.

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('./session', () => ({ useSession: () => session.value }));

const DEFINE = 'number-series.define';
const CODE_HINT_EN = "A code like SI.2026 is a member of series SI's family; a number rule may choose it.";
const LAST_SEQUENCE_HINT_EN = 'The last number already used; the first new number follows it. Above 0, only a person can define the series.';
const LAST_SEQUENCE_HINT_ET = 'Viimane juba kasutatud number; esimene uus number tuleb selle järel. Kui see on nullist suurem, saab seeria määrata ainult inimene.';

const escapeRe = (s: string) => s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
const startsWith = (label: string) => new RegExp(`^${escapeRe(label)}`);

/** A GET of the mock as the browser makes it (metadata is read with plain JSON.parse, as HttpApiClient does). */
function get(server: MockServer, path: string, email: string): unknown {
  const res = server.handle({ method: 'GET', url: path, headers: { authorization: `Bearer dev:${email}`, 'x-company-id': 'demo' }, body: '' });
  expect(res.status, `GET ${path} as ${email}`).toBe(200);
  return JSON.parse(typeof res.body === 'string' ? res.body : JSON.stringify(res.body ?? null));
}

/** The mock's catalogue and views, and what GET /me/commands lists for the user in the demo company. */
function mockFor(email: string): { catalog: ContractCatalog; views: ViewDefinition[]; commands: string[] } {
  const server = new MockServer();
  const catalog = adaptCatalog(get(server, '/contracts', email));
  const views = get(server, '/views', email) as ViewDefinition[];
  const commands = (get(server, '/me/commands', email) as { commands: string[] }).commands;
  return { catalog, views, commands };
}

function open(email: string, scopes: string[], locale: Locale = 'en') {
  const { catalog, views, commands } = mockFor(email);
  const client = fakeClient();
  auth.user = { id: 'u1', name: 'Dev', email, tenant: 'dev', scopes, accessToken: `dev:${email}` };
  session.value = {
    client,
    catalog,
    views,
    companies: [],
    company: { id: 'demo', name: 'Demo OÜ', baseCurrency: 'EUR' },
    switchCompany: () => {},
    commandLabel: (name) => name,
    userScopes: scopes,
    permitted: (name) => commands.includes(name),
  };
  const utils = renderIn(<RouterProvider router={listRouter()} />, locale);
  return { client, commands, ...utils };
}

/** The number series list, with the routes its action may open (a form view or the generated command form). */
function listRouter() {
  return createMemoryRouter(
    [
      { path: '/views/:id', element: <ViewPage /> },
      { path: '/commands/:name', element: <CommandPage /> },
    ],
    { initialEntries: ['/views/number-series.list'] },
  );
}

/** The list's actions named <paramref name="label"/>: a link or a button. */
function actionsNamed(label: string): HTMLElement[] {
  return [...screen.queryAllByRole('link', { name: label }), ...screen.queryAllByRole('button', { name: label })];
}

describe('RDN105: Setup → Number series offers Define number series (decision 26)', () => {
  it('the mock lists number-series.define for P (setup.admin) and the number series list is a setup grid', () => {
    // Preconditions of RDN105 on the mock: the generated contracts offer the command, /me/commands lists it for P.
    const { catalog, views, commands } = mockFor('admin@dev');
    expect(catalog.commands.map((c) => c.name)).toContain(DEFINE);
    expect(commands).toContain(DEFINE);
    expect(commands).not.toContain('number-series.index-prefixes');
    expect(views.find((v) => v.id === 'number-series.list')?.kind).toBe('grid');
  });

  it('P sees Define number series on the list', async () => {
    open('admin@dev', ['setup.admin']);
    expect(await screen.findByRole('heading', { level: 1, name: 'Number series' })).toBeInTheDocument();
    await waitFor(() => expect(actionsNamed('Define number series')).toHaveLength(1));
  });

  it('in Estonian the action is Määra numbriseeria', async () => {
    open('admin@dev', ['setup.admin'], 'et');
    expect(await screen.findByRole('heading', { level: 1, name: 'Numbriseeriad' })).toBeInTheDocument();
    await waitFor(() => expect(actionsNamed('Määra numbriseeria')).toHaveLength(1));
  });

  it('opens the generated form of number-series.define with the code hint and the last sequence hint', async () => {
    const { user } = open('admin@dev', ['setup.admin']);
    await waitFor(() => expect(actionsNamed('Define number series')).toHaveLength(1));

    await user.click(actionsNamed('Define number series')[0]!);

    expect(await screen.findByRole('heading', { name: 'Define number series' })).toBeInTheDocument();
    expect(screen.queryByRole('heading', { level: 1, name: 'Number series' })).not.toBeInTheDocument();
    expect(screen.getAllByLabelText(startsWith('Code')).length).toBeGreaterThan(0);
    expect(screen.getAllByLabelText(startsWith('Last sequence')).length).toBeGreaterThan(0);
    // The hints may sit behind "More fields" (a closed disclosure); they are on the form either way.
    expect(document.body.textContent).toContain(CODE_HINT_EN);
    expect(document.body.textContent).toContain(LAST_SEQUENCE_HINT_EN);
  });

  it('the Estonian form shows the Estonian last sequence hint', async () => {
    const { user } = open('admin@dev', ['setup.admin'], 'et');
    await waitFor(() => expect(actionsNamed('Määra numbriseeria')).toHaveLength(1));

    await user.click(actionsNamed('Määra numbriseeria')[0]!);

    expect(await screen.findByRole('heading', { name: 'Määra numbriseeria' })).toBeInTheDocument();
    expect(document.body.textContent).toContain(LAST_SEQUENCE_HINT_ET);
  });

  it('submits number-series.define from the form, as every command form', async () => {
    // "Simulate, then Execute, as every command form": a generated form without lines previews only when its view asks for
    // it (customer.create does not simulate, FormRenderer.test), so this asserts what every form does: the form's button
    // executes number-series.define with the values typed, in the active company, and a simulation, if the form runs one,
    // is of the same command and comes first.
    const { user, client } = open('admin@dev', ['setup.admin']);
    await waitFor(() => expect(actionsNamed('Define number series')).toHaveLength(1));
    await user.click(actionsNamed('Define number series')[0]!);
    await screen.findByRole('heading', { name: 'Define number series' });

    await user.type(screen.getAllByLabelText(startsWith('Code'))[0]!, 'RC');
    await user.type(screen.getAllByLabelText(startsWith('Prefix'))[0]!, 'RC-');
    const width = screen.getAllByLabelText(startsWith('Width'))[0]!;
    await user.clear(width);
    await user.type(width, '0');
    await user.tab();
    expect(client.execute).not.toHaveBeenCalled();
    const simulatedBefore = client.simulate.mock.calls.length;
    await user.click(screen.getByRole('button', { name: 'Define number series' }));

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    const [command, payload, companyId] = client.execute.mock.calls[0]!;
    expect(command).toBe(DEFINE);
    expect(companyId).toBe('demo');
    expect(payload).toMatchObject({ code: 'RC', prefix: 'RC-' });
    expect(client.simulate.mock.calls.slice(0, simulatedBefore).every(([name]) => name === DEFINE)).toBe(true);
  });

  it('a session without number-series.define sees no such action', async () => {
    const { commands } = open('accountant@dev', ['customer.write', 'sales.post']);
    expect(commands, 'precondition: the accountant may not define series').not.toContain(DEFINE);

    expect(await screen.findByRole('heading', { level: 1, name: 'Number series' })).toBeInTheDocument();
    expect(actionsNamed('Define number series')).toHaveLength(0);
  });

  it('a session that permits everything but number-series.define sees no such action either', async () => {
    // The offer follows the session's permitted (ui-permissions U69), not the scopes alone: setup.admin is in the token.
    const { catalog, views, commands } = mockFor('admin@dev');
    auth.user = { id: 'u1', name: 'Dev', email: 'admin@dev', tenant: 'dev', scopes: ['setup.admin'], accessToken: 'dev:admin@dev' };
    session.value = {
      client: fakeClient(),
      catalog,
      views,
      companies: [],
      company: { id: 'demo', name: 'Demo OÜ', baseCurrency: 'EUR' },
      switchCompany: () => {},
      commandLabel: (name) => name,
      userScopes: ['setup.admin'],
      permitted: (name) => name !== DEFINE && commands.includes(name),
    };
    renderIn(<RouterProvider router={listRouter()} />);

    expect(await screen.findByRole('heading', { level: 1, name: 'Number series' })).toBeInTheDocument();
    expect(actionsNamed('Define number series')).toHaveLength(0);
  });
});
