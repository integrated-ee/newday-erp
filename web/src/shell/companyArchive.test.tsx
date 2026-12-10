import { act, screen, waitFor, within } from '@testing-library/react';
import { createMemoryRouter, RouterProvider } from 'react-router';
import type { Company } from '../api/client';
import type { CommandMeta, ContractCatalog, Locale, TypedError } from '../contracts/types';
import { commandIdField, contractCatalog, customerCreate, fakeClient, refused, result } from '../test/fixtures';
import { renderIn } from '../test/render';
import type { ViewDefinition } from '../views/viewDefinition';
import { AppFrame } from './AppFrame';
import { CommandPage } from './pages';
import { SessionProvider, useSession } from './session';

// docs/specs/company-archive.md section 6 (#699), CA49-CA58, and the web half of CA52. The real SessionProvider and the
// real AppFrame run with a fake API client (the HTTP client module is replaced) and a scripted company list: the list
// is asked with includeArchived (http.companies.test.ts), every row says `archived`, and the app splits it. A commit of
// company.archive / company.unarchive changes the scripted list as the server would, so reading the list again shows it.
//
// The texts of the group, the banner and its action are the spec's own. The notice of CA53 has no wording in the spec:
// it is found as the text that names both companies.

type Client = ReturnType<typeof fakeClient>;

const api: { client: Client | null } = { client: null };

vi.mock('../api/http', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../api/http')>()),
  HttpApiClient: vi.fn(function HttpApiClient() {
    return api.client;
  }),
}));

vi.mock('../auth/AuthProvider', () => ({
  useAuth: () => ({
    service: { getUser: async () => null },
    signInAgain: async () => {},
    user: { id: 'p-1', name: 'Dev Admin', email: 'admin@dev', tenant: 'dev', scopes: ['setup.admin', 'customer.write'], accessToken: 'dev:admin@dev' },
  }),
}));

const COMPANY_KEY = 'newday.company';

const BANNER = {
  en: 'This company is archived. Everything can be looked at; nothing can be changed.',
  et: 'See ettevõte on arhiveeritud. Kõike saab vaadata, midagi muuta ei saa.',
} as const;
const BANNER_ACTION = { en: 'Unarchive company', et: 'Taasta arhiivist' } as const;
const GROUP = { en: (n: number) => `Archived (${n})`, et: (n: number) => `Arhiveeritud (${n})` } as const;
const SWITCHER = { en: /Switch company/, et: /Vaheta ettevõtet/ } as const;

// The two commands as the generated metadata describes them (CA60): kernel commands, [RequiresReason], setup.admin.
const archiveCompany: CommandMeta = {
  name: 'company.archive',
  module: 'kernel',
  label: { en: 'Archive company', et: 'Arhiveeri ettevõte' },
  keywords: { en: ['archive', 'hide'], et: ['arhiveeri', 'peida'] },
  simulate: true,
  scopes: ['setup.admin'],
  requiresReason: true,
  fields: [commandIdField],
};
const unarchiveCompany: CommandMeta = {
  name: 'company.unarchive',
  module: 'kernel',
  label: { en: 'Unarchive company', et: 'Taasta ettevõte arhiivist' },
  keywords: { en: ['unarchive', 'restore'], et: ['taasta'] },
  simulate: true,
  scopes: ['setup.admin'],
  requiresReason: true,
  fields: [commandIdField],
};
// customer.create with one required field and a preview, so the form simulates once the name is typed (CA52).
const createCustomer: CommandMeta = { ...customerCreate, simulate: true, fields: [commandIdField, customerCreate.fields.find((f) => f.name === 'name')!] };
const customerForm: ViewDefinition = {
  id: 'customer.new',
  version: 1,
  kind: 'form',
  title: { en: 'Create customer', et: 'Loo klient' },
  command: 'customer.create',
  preview: 'journal-lines',
};

const catalog: ContractCatalog = {
  ...contractCatalog,
  commands: [createCustomer, archiveCompany, unarchiveCompany],
  // The server's texts for the refusal (CA52, CA60): message and next step in both languages.
  messages: {
    errors: {
      'company.archived': {
        message: { en: 'The company is archived: {command:command} cannot be run in it.', et: 'Ettevõte on arhiveeritud: käsku {command:command} ei saa selles käivitada.' },
        nextStep: { en: 'A person with the company setup role can unarchive the company.', et: 'Ettevõtte seadistuse rolliga inimene saab ettevõtte arhiivist taastada.' },
      },
    },
    facts: {},
    values: {},
    scopes: {},
  },
};

const archivedError: TypedError = {
  code: 'company.archived',
  message: 'Company a is archived: customer.create is refused.',
  field: null,
  rule: 'company-not-archived',
  suggestion: { command: 'company.unarchive', reason: 'A person with the company setup role can unarchive the company.' },
  args: { command: 'customer.create' },
};

const co = (id: string, name: string, archived: boolean): Company => ({ id, name, baseCurrency: 'EUR', timeZone: 'Europe/Tallinn', archived });

/** Which company the page is in, read from the session the pages get. */
function Probe() {
  const { company } = useSession();
  return <p data-testid="in-company">{company.id}</p>;
}

interface Given {
  /** The list as the server answers `GET /companies?includeArchived=true`, in its order; changed by the two commands. */
  companies: Company[];
  /** The company id the browser remembers (`newday.company`), if any. */
  remembered?: string;
  path?: string;
  locale?: Locale;
}

function given({ companies, remembered, path = '/', locale = 'en' }: Given) {
  if (remembered !== undefined) window.localStorage.setItem(COMPANY_KEY, remembered);
  let list = companies.map((c) => ({ ...c }));
  const client = fakeClient();
  client.getContracts.mockResolvedValue(catalog);
  client.getViews.mockResolvedValue([customerForm]);
  client.listCompanies.mockImplementation(async () => list.map((c) => ({ ...c })));
  client.execute.mockImplementation(async (command, _payload, companyId) => {
    if (command === 'company.archive' || command === 'company.unarchive') {
      const archived = command === 'company.archive';
      list = list.map((c) => (c.id === companyId ? { ...c, archived } : c));
    }
    return result({ status: 'committed' });
  });
  api.client = client;

  const router = createMemoryRouter(
    [
      {
        element: <AppFrame />,
        children: [
          { path: '/', element: <Probe /> },
          { path: '/elsewhere', element: <p>Elsewhere page</p> },
          { path: '/commands/:name', element: <CommandPage /> },
        ],
      },
    ],
    { initialEntries: [path] },
  );
  const utils = renderIn(
    <SessionProvider apiBaseUrl="/api">
      <RouterProvider router={router} />
    </SessionProvider>,
    locale,
  );
  return { client, router, ...utils };
}

/** The innermost elements whose text contains every one of `parts`. */
function innermostWith(...parts: string[]): HTMLElement[] {
  const has = (el: Element) => parts.every((p) => (el.textContent ?? '').includes(p));
  return Array.from(document.body.querySelectorAll<HTMLElement>('*')).filter((el) => has(el) && !Array.from(el.children).some(has));
}

const bannerShown = (locale: Locale = 'en') => innermostWith(BANNER[locale]).length > 0;

/** The page's company, after the app has loaded. */
async function inCompany(): Promise<string> {
  return (await screen.findByTestId('in-company')).textContent ?? '';
}

/** The banner's action: a button or a link with its text. */
function bannerAction(locale: Locale = 'en'): HTMLElement | null {
  return screen.queryByRole('button', { name: BANNER_ACTION[locale] }) ?? screen.queryByRole('link', { name: BANNER_ACTION[locale] });
}

/** Opens the company switcher in the top bar and answers the open menu. */
async function openSwitcher(user: ReturnType<typeof given>['user'], locale: Locale = 'en'): Promise<HTMLElement> {
  await user.click(await screen.findByRole('button', { name: SWITCHER[locale] }));
  return screen.findByRole('menu');
}

/** The archived group's toggle in the switcher: a menu item (a submenu) or a button that folds a list open. */
function groupToggle(menu: HTMLElement, name: string): HTMLElement | null {
  return within(menu).queryByRole('menuitem', { name }) ?? within(menu).queryByRole('button', { name });
}

/** No element with exactly this text is on screen (absent, or rendered hidden inside a closed group). */
function notShown(text: string, container: HTMLElement = document.body) {
  for (const el of within(container).queryAllByText(text)) expect(el, `"${text}" is on screen`).not.toBeVisible();
}

const precedes = (a: Node, b: Node) => (a.compareDocumentPosition(b) & Node.DOCUMENT_POSITION_FOLLOWING) !== 0;

const alpha = co('a', 'Alpha OÜ', true);
const beta = co('b', 'Beta AS', false);
const gamma = co('c', 'Gamma OÜ', false);
const zeta = co('z', 'Zeta AS', false);

describe('CA49, CA50: the switcher splits the list by archived', () => {
  it('CA49 the switcher lists the active companies, then a closed group "Archived (1)" that lists A when opened', async () => {
    const { user } = given({ companies: [alpha, beta, gamma], remembered: 'b' });
    expect(await inCompany()).toBe('b');

    const menu = await openSwitcher(user);

    expect(menu).toHaveTextContent('Beta AS');
    expect(menu).toHaveTextContent('Gamma OÜ');
    // The archived company is not among the active ones while the group is closed.
    notShown('Alpha OÜ');
    const group = groupToggle(menu, GROUP.en(1));
    expect(group, 'a group named "Archived (1)"').not.toBeNull();
    expect(group).toHaveAttribute('aria-expanded', 'false');
    const lastActive = within(menu).getByText('Gamma OÜ');
    expect(precedes(lastActive, group!), 'the group is below the active companies').toBe(true);

    await user.click(group!);

    expect(await screen.findByText('Alpha OÜ')).toBeVisible();
    expect(group).toHaveAttribute('aria-expanded', 'true');
  });

  it('CA49 in Estonian the group is "Arhiveeritud (1)"', async () => {
    const { user } = given({ companies: [alpha, beta, gamma], remembered: 'b', locale: 'et' });
    expect(await inCompany()).toBe('b');

    const menu = await openSwitcher(user, 'et');

    expect(groupToggle(menu, GROUP.et(1))).not.toBeNull();
    expect(within(menu).queryByText(/Archived/)).not.toBeInTheDocument();
  });

  it('CA49 the count is the number of archived companies: two archived give "Archived (2)" with both inside', async () => {
    const delta = co('d', 'Delta OÜ', true);
    const { user } = given({ companies: [alpha, beta, delta, gamma], remembered: 'b' });
    expect(await inCompany()).toBe('b');

    const menu = await openSwitcher(user);
    const group = groupToggle(menu, GROUP.en(2));
    expect(group).not.toBeNull();
    notShown('Delta OÜ');

    await user.click(group!);

    expect(await screen.findByText('Alpha OÜ')).toBeVisible();
    expect(screen.getByText('Delta OÜ')).toBeVisible();
  });

  it('CA50 without an archived company the switcher has no group', async () => {
    const { user } = given({ companies: [beta, gamma], remembered: 'b' });
    expect(await inCompany()).toBe('b');

    const menu = await openSwitcher(user);

    expect(menu).toHaveTextContent('Beta AS');
    expect(menu).toHaveTextContent('Gamma OÜ');
    expect(within(menu).queryByText(/Archived/)).not.toBeInTheDocument();
    expect(within(menu).queryByRole('menuitem', { name: /Archived/ })).not.toBeInTheDocument();
  });

  it('CA50 companies without the flag (an older server) are all active: no group', async () => {
    const older = [beta, gamma].map(({ archived: _none, ...rest }) => rest);
    const { user } = given({ companies: older, remembered: 'b' });
    expect(await inCompany()).toBe('b');

    const menu = await openSwitcher(user);

    expect(menu).toHaveTextContent('Gamma OÜ');
    expect(within(menu).queryByText(/Archived/)).not.toBeInTheDocument();
    expect(bannerShown()).toBe(false);
  });
});

describe('CA51: picking an archived company', () => {
  it('CA51 picking A from the group puts the app in A, remembers it, and every page shows the banner with its action', async () => {
    const { user, router } = given({ companies: [alpha, beta, gamma], remembered: 'b' });
    expect(await inCompany()).toBe('b');
    expect(bannerShown(), 'no banner in an active company').toBe(false);

    const menu = await openSwitcher(user);
    const group = groupToggle(menu, GROUP.en(1));
    expect(group, 'a group named "Archived (1)"').not.toBeNull();
    await user.click(group!);
    await user.click(await screen.findByText('Alpha OÜ'));

    await waitFor(() => expect(screen.getByTestId('in-company').textContent).toBe('a'));
    expect(window.localStorage.getItem(COMPANY_KEY)).toBe('a');
    await waitFor(() => expect(bannerShown()).toBe(true));
    expect(bannerAction()).not.toBeNull();
    // The banner does not replace the page: it loads as in any company.
    expect(screen.getByTestId('in-company')).toBeVisible();

    await act(() => router.navigate('/elsewhere'));
    expect(await screen.findByText('Elsewhere page')).toBeVisible();
    expect(bannerShown()).toBe(true);
    expect(bannerAction()).not.toBeNull();

    await act(() => router.navigate('/commands/customer.create'));
    expect(await screen.findByRole('form', { name: 'Create customer' })).toBeVisible();
    expect(bannerShown()).toBe(true);
  });

  it('CA51 the banner\'s action opens the company.unarchive form, which unarchives the company the app is in', async () => {
    const { user, client } = given({ companies: [alpha, beta], remembered: 'a' });
    expect(await inCompany()).toBe('a');
    const action = await waitFor(() => {
      const found = bannerAction();
      expect(found, 'the banner\'s "Unarchive company" action').not.toBeNull();
      return found!;
    });

    await user.click(action);

    const form = await screen.findByRole('form', { name: 'Unarchive company' });
    await user.type(within(form).getByRole('textbox', { name: /^Reason/ }), 'Back in use');
    await user.click(within(form).getByRole('button', { name: 'Unarchive company' }));

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    const [name, payload, companyId] = client.execute.mock.calls[0]!;
    expect(name).toBe('company.unarchive');
    expect(companyId).toBe('a');
    expect(payload['provenance']).toEqual({ reason: 'Back in use' });
  });

  it('CA51 in Estonian the banner and its action are the Estonian texts', async () => {
    given({ companies: [alpha, beta], remembered: 'a', locale: 'et' });
    expect(await inCompany()).toBe('a');

    await waitFor(() => expect(bannerShown('et')).toBe(true));
    expect(bannerAction('et')).not.toBeNull();
    expect(bannerShown('en')).toBe(false);
  });
});

describe('CA52: a command in an archived company shows company.archived as any typed error', () => {
  it('CA52 the simulation and a submit of Create customer show the text and the next step; the next step opens Unarchive company', async () => {
    const { user, client } = given({ companies: [alpha, beta], remembered: 'a', path: '/commands/customer.create' });
    client.simulate.mockResolvedValue(refused(archivedError));
    client.execute.mockResolvedValue(refused(archivedError));
    const form = await screen.findByRole('form', { name: 'Create customer' });

    await user.type(within(form).getByRole('textbox', { name: /^Name/ }), 'Acme');
    await user.tab();

    // The simulation panel: the refusal in the catalogue's words, with its next step.
    const preview = await screen.findByRole('complementary', { name: 'Simulation' });
    await waitFor(() => expect(preview).toHaveTextContent('The company is archived: Create customer cannot be run in it.'));
    expect(preview).toHaveTextContent('Next step: A person with the company setup role can unarchive the company.');
    expect(client.simulate.mock.calls.every(([, , companyId]) => companyId === 'a')).toBe(true);

    await user.click(within(form).getByRole('button', { name: 'Create customer' }));

    const alert = await waitFor(() => {
      const found = screen.getAllByRole('alert').find((a) => (a.textContent ?? '').includes('The company is archived: Create customer cannot be run in it.'));
      expect(found).toBeDefined();
      return found!;
    });
    expect(alert).toHaveTextContent('company.archived');
    expect(alert).toHaveTextContent('Next step: A person with the company setup role can unarchive the company.');
    expect(client.execute).toHaveBeenCalledWith('customer.create', expect.anything(), 'a');

    await user.click(within(alert).getByRole('button', { name: 'Unarchive company' }));
    const leave = screen.queryByRole('alertdialog');
    if (leave) await user.click(within(leave).getByRole('button', { name: 'Leave' }));

    expect(await screen.findByRole('form', { name: 'Unarchive company' })).toBeVisible();
  });

  it('CA52 in Estonian a submit shows the Estonian text and next step with the Estonian button', async () => {
    const { user, client } = given({ companies: [alpha, beta], remembered: 'a', path: '/commands/customer.create', locale: 'et' });
    client.simulate.mockResolvedValue(refused(archivedError));
    client.execute.mockResolvedValue(refused(archivedError));
    const form = await screen.findByRole('form', { name: 'Loo klient' });

    await user.type(within(form).getByRole('textbox', { name: /^Nimi/ }), 'Acme');
    await user.click(within(form).getByRole('button', { name: 'Loo klient' }));

    const alert = await waitFor(() => {
      const found = screen.getAllByRole('alert').find((a) => (a.textContent ?? '').includes('Ettevõte on arhiveeritud: käsku Loo klient ei saa selles käivitada.'));
      expect(found).toBeDefined();
      return found!;
    });
    expect(alert).toHaveTextContent('Järgmine samm: Ettevõtte seadistuse rolliga inimene saab ettevõtte arhiivist taastada.');
    expect(alert).not.toHaveTextContent('A person with the company setup role');
    expect(within(alert).getByRole('button', { name: 'Taasta ettevõte arhiivist' })).toBeVisible();
  });
});

/** Fills the reason of the open command form and submits it. */
async function submitWithReason(user: ReturnType<typeof given>['user'], formName: string, reason: string) {
  const form = await screen.findByRole('form', { name: formName });
  await user.type(within(form).getByRole('textbox', { name: /^Reason/ }), reason);
  await user.click(within(form).getByRole('button', { name: formName }));
}

describe('CA53, CA54: after company.archive commits in the company the app is in', () => {
  it('CA53 the list is read again; the app moves to the first active company by name, remembers it and says so naming both', async () => {
    const { user, client, router } = given({ companies: [alpha, beta, gamma, zeta], remembered: 'b', path: '/commands/company.archive' });
    await screen.findByRole('form', { name: 'Archive company' });
    const listedBefore = client.listCompanies.mock.calls.length;
    expect(innermostWith('Beta AS', 'Gamma OÜ'), 'no notice before the archive').toHaveLength(0);

    await submitWithReason(user, 'Archive company', 'Trial copy');

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    const [name, payload, companyId] = client.execute.mock.calls[0]!;
    expect(name).toBe('company.archive');
    expect(companyId).toBe('b');
    expect(payload['provenance']).toEqual({ reason: 'Trial copy' });
    await waitFor(() => expect(client.listCompanies.mock.calls.length).toBeGreaterThan(listedBefore));

    // The notice names the archived company and the one the app is now in.
    await waitFor(() => expect(innermostWith('Beta AS', 'Gamma OÜ').length).toBeGreaterThan(0));
    await waitFor(() => expect(window.localStorage.getItem(COMPANY_KEY)).toBe('c'));
    expect(screen.getByRole('button', { name: SWITCHER.en })).toHaveAccessibleName(/Gamma OÜ/);
    expect(bannerShown(), 'Gamma is active: no banner').toBe(false);

    await act(() => router.navigate('/'));
    expect(await inCompany()).toBe('c');
  });

  it('CA53 the move goes by name, not by the order the list arrives in', async () => {
    // The server lists by name (CA29); should it not, the app still picks the first active company by name.
    const { user, client, router } = given({ companies: [zeta, beta, alpha, gamma], remembered: 'b', path: '/commands/company.archive' });

    await submitWithReason(user, 'Archive company', 'Trial copy');

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    await waitFor(() => expect(window.localStorage.getItem(COMPANY_KEY)).toBe('c'));
    await act(() => router.navigate('/'));
    expect(await inCompany()).toBe('c');
  });

  it('CA53 after the move the switcher lists Beta in the archived group', async () => {
    const { user, client } = given({ companies: [alpha, beta, gamma], remembered: 'b', path: '/commands/company.archive' });

    await submitWithReason(user, 'Archive company', 'Trial copy');
    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    await waitFor(() => expect(window.localStorage.getItem(COMPANY_KEY)).toBe('c'));

    const menu = await openSwitcher(user);
    expect(menu).toHaveTextContent('Gamma OÜ');
    // Beta is no longer among the active companies (the notice may still name it, outside the menu).
    notShown('Beta AS', menu);
    expect(groupToggle(menu, GROUP.en(2))).not.toBeNull();
  });

  it('CA53 a refused company.archive moves nothing and reads nothing again', async () => {
    const { user, client } = given({ companies: [alpha, beta, gamma], remembered: 'b', path: '/commands/company.archive' });
    client.execute.mockResolvedValue(
      refused({ code: 'auth.not-permitted', message: 'Not permitted.', field: null, rule: 'scope', suggestion: null }),
    );
    await screen.findByRole('form', { name: 'Archive company' });
    const listedBefore = client.listCompanies.mock.calls.length;

    await submitWithReason(user, 'Archive company', 'Trial copy');
    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    await new Promise((r) => setTimeout(r, 50));

    expect(client.listCompanies.mock.calls.length).toBe(listedBefore);
    expect(window.localStorage.getItem(COMPANY_KEY)).toBe('b');
    expect(innermostWith('Beta AS', 'Gamma OÜ')).toHaveLength(0);
    expect(screen.getByRole('button', { name: SWITCHER.en })).toHaveAccessibleName(/Beta AS/);
  });

  // Coordinator decision on CA53 (#699): after the move the app opens the new company's Home, not the archive form, and
  // the notice ("{B} was archived. You are now in {C}.") is shown there until the person closes it or navigates on.
  const NOTICE = { en: 'Beta AS was archived. You are now in Gamma OÜ.', et: 'Beta AS arhiveeriti. Oled nüüd ettevõttes Gamma OÜ.' } as const;

  it('CA53 after the move the app is on the new company\'s Home, the archive form is gone and the notice is on Home', async () => {
    const { user, client, router } = given({ companies: [alpha, beta, gamma, zeta], remembered: 'b', path: '/commands/company.archive' });

    await submitWithReason(user, 'Archive company', 'Trial copy');
    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));

    await waitFor(() => expect(router.state.location.pathname).toBe('/'));
    expect(await inCompany()).toBe('c');
    expect(screen.queryByRole('form', { name: 'Archive company' })).not.toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'Archive company' })).not.toBeInTheDocument();
    await waitFor(() => expect(innermostWith(NOTICE.en).length).toBeGreaterThan(0));
    expect(innermostWith(NOTICE.en)[0]).toBeVisible();
  });

  it('CA53 in Estonian the notice on Home is the Estonian text', async () => {
    const { user, client, router } = given({ companies: [alpha, beta, gamma], remembered: 'b', path: '/commands/company.archive', locale: 'et' });

    const form = await screen.findByRole('form', { name: 'Arhiveeri ettevõte' });
    await user.type(within(form).getByRole('textbox', { name: /^Põhjus/ }), 'Proovikoopia');
    await user.click(within(form).getByRole('button', { name: 'Arhiveeri ettevõte' }));
    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));

    await waitFor(() => expect(router.state.location.pathname).toBe('/'));
    await waitFor(() => expect(innermostWith(NOTICE.et).length).toBeGreaterThan(0));
    expect(innermostWith(NOTICE.en)).toHaveLength(0);
  });

  it('CA53 the notice survives the automatic move to Home and is gone after the person\'s own next navigation', async () => {
    const { user, client, router } = given({ companies: [alpha, beta, gamma], remembered: 'b', path: '/commands/company.archive' });

    await submitWithReason(user, 'Archive company', 'Trial copy');
    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    await waitFor(() => expect(router.state.location.pathname).toBe('/'));
    expect(await inCompany()).toBe('c');
    await waitFor(() => expect(innermostWith(NOTICE.en).length).toBeGreaterThan(0));

    await act(() => router.navigate('/elsewhere'));

    expect(await screen.findByText('Elsewhere page')).toBeVisible();
    await waitFor(() => expect(innermostWith(NOTICE.en)).toHaveLength(0));
    expect(innermostWith('Beta AS', 'Gamma OÜ'), 'no other text naming both stays either').toHaveLength(0);
  });

  it('CA54 with no other active company the location does not change: the app stays on the archive form\'s route', async () => {
    const { user, client, router } = given({ companies: [alpha, beta], remembered: 'b', path: '/commands/company.archive' });
    await screen.findByRole('form', { name: 'Archive company' });
    const listedBefore = client.listCompanies.mock.calls.length;

    await submitWithReason(user, 'Archive company', 'Last one');
    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    await waitFor(() => expect(client.listCompanies.mock.calls.length).toBeGreaterThan(listedBefore));
    await waitFor(() => expect(bannerShown()).toBe(true));
    await new Promise((r) => setTimeout(r, 50));

    expect(router.state.location.pathname).toBe('/commands/company.archive');
    expect(screen.queryByTestId('in-company'), 'Home is not opened').not.toBeInTheDocument();
    expect(window.localStorage.getItem(COMPANY_KEY)).toBe('b');
  });

  it('CA54 with no other active company the app stays in B and shows the banner', async () => {
    const { user, client, router } = given({ companies: [alpha, beta], remembered: 'b', path: '/commands/company.archive' });
    await screen.findByRole('form', { name: 'Archive company' });
    const listedBefore = client.listCompanies.mock.calls.length;
    expect(bannerShown()).toBe(false);

    await submitWithReason(user, 'Archive company', 'Last one');

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    await waitFor(() => expect(client.listCompanies.mock.calls.length).toBeGreaterThan(listedBefore));
    await waitFor(() => expect(bannerShown()).toBe(true));
    expect(bannerAction()).not.toBeNull();
    expect(screen.getByRole('button', { name: SWITCHER.en })).toHaveAccessibleName(/Beta AS/);
    expect(window.localStorage.getItem(COMPANY_KEY)).toBe('b');
    expect(innermostWith('Beta AS', 'Alpha OÜ'), 'no move to the other, archived company').toHaveLength(0);

    await act(() => router.navigate('/'));
    expect(await inCompany()).toBe('b');
  });
});

describe('CA55: after company.unarchive commits', () => {
  it('CA55 the list is read again, the banner is gone and A is among the active companies', async () => {
    const { user, client, router } = given({ companies: [alpha, beta], remembered: 'a', path: '/commands/company.unarchive' });
    await screen.findByRole('form', { name: 'Unarchive company' });
    await waitFor(() => expect(bannerShown()).toBe(true));
    const listedBefore = client.listCompanies.mock.calls.length;

    await submitWithReason(user, 'Unarchive company', 'Back in use');

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    expect(client.execute.mock.calls[0]![0]).toBe('company.unarchive');
    expect(client.execute.mock.calls[0]![2]).toBe('a');
    await waitFor(() => expect(client.listCompanies.mock.calls.length).toBeGreaterThan(listedBefore));
    await waitFor(() => expect(bannerShown()).toBe(false));
    expect(bannerAction()).toBeNull();

    await act(() => router.navigate('/'));
    expect(await inCompany()).toBe('a');
    const menu = await openSwitcher(user);
    expect(menu).toHaveTextContent('Alpha OÜ');
    expect(menu).toHaveTextContent('Beta AS');
    expect(within(menu).queryByText(/Archived/), 'no archived company is left: no group').not.toBeInTheDocument();
  });
});

describe('CA56-CA58: the company the app opens at load', () => {
  it('CA56 a remembered archived company is opened, with the banner', async () => {
    given({ companies: [alpha, beta, gamma], remembered: 'a' });

    expect(await inCompany()).toBe('a');
    await waitFor(() => expect(bannerShown()).toBe(true));
    expect(screen.getByRole('button', { name: SWITCHER.en })).toHaveAccessibleName(/Alpha OÜ/);
  });

  it('CA56 a remembered active company is opened, without the banner', async () => {
    given({ companies: [alpha, beta, gamma], remembered: 'c' });

    expect(await inCompany()).toBe('c');
    expect(bannerShown()).toBe(false);
  });

  it('CA57 with nothing remembered the first active company by name is opened, not the first of the list', async () => {
    given({ companies: [alpha, beta, gamma] });

    expect(await inCompany()).toBe('b');
    expect(bannerShown()).toBe(false);
  });

  it('CA57 a remembered company that is no longer in the list is treated as nothing remembered', async () => {
    given({ companies: [alpha, beta, gamma], remembered: 'gone' });

    expect(await inCompany()).toBe('b');
    expect(bannerShown()).toBe(false);
  });

  it('CA57 the first active company by name, whatever order the list arrives in', async () => {
    given({ companies: [gamma, alpha, beta] });

    expect(await inCompany()).toBe('b');
  });

  it('CA58 with nothing remembered and no active company the first archived one is opened, with the banner', async () => {
    const delta = co('d', 'Delta OÜ', true);
    given({ companies: [alpha, delta] });

    expect(await inCompany()).toBe('a');
    await waitFor(() => expect(bannerShown()).toBe(true));
    expect(bannerAction()).not.toBeNull();
  });
});
