import { screen, waitFor, within } from '@testing-library/react';
import { createMemoryRouter, Link, Outlet, RouterProvider, useLocation, useNavigate } from 'react-router';
import type { AuthUser } from '../auth/auth';
import { formatDate } from '../format/date';
import { contractCatalog, customerCreate, fakeClient, refused, result, salesPostInvoice } from '../test/fixtures';
import { renderIn } from '../test/render';
import type { ViewDefinition } from '../views/viewDefinition';
import { ViewPage } from './pages';
import type { Session } from './session';

// Spec form-usability F12–F17 (#237): an unposted invoice was lost without a question on a sidebar click,
// Back, reload, or the refusal's Next step button. A dirty form now asks in an in-app dialog; a clean or
// committed form never asks. And F18 on the page: /views/sales.invoice (where Ctrl+K and the list button
// go) opens with today's posting date, which does not count as a change.

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('./session', () => ({ useSession: () => session.value }));

const invoiceView: ViewDefinition = {
  id: 'sales.invoice',
  version: 1,
  kind: 'form',
  title: { en: 'New sales invoice', et: 'Uus müügiarve' },
  command: 'sales.post-invoice',
  defaults: { postingDate: '$today' },
};

function Shell() {
  const navigate = useNavigate();
  const location = useLocation();
  return (
    <>
      <nav>
        <Link to="/elsewhere">Customers</Link>
        <button type="button" onClick={() => void navigate(-1)}>
          Back
        </button>
      </nav>
      <output aria-label="Location">{location.pathname}</output>
      <Outlet />
    </>
  );
}

function given(client = fakeClient(), locale: 'en' | 'et' = 'en') {
  auth.user = { id: 'u1', name: 'Dev', email: 'dev@dev', tenant: 'dev', scopes: [], accessToken: 'dev:dev@dev' };
  session.value = {
    client,
    catalog: { ...contractCatalog, commands: [customerCreate, salesPostInvoice] },
    views: [invoiceView],
    companies: [],
    company: { id: 'c1', name: 'Demo OÜ', baseCurrency: 'EUR' },
    switchCompany: () => {},
    commandLabel: (name) => (name === 'currency.create' ? 'Create currency' : name),
  };
  const router = createMemoryRouter(
    [
      {
        element: <Shell />,
        children: [
          { path: '/views/:id', element: <ViewPage /> },
          { path: '/elsewhere', element: <p>Elsewhere page</p> },
          { path: '/commands/:name', element: <p>Command page</p> },
        ],
      },
    ],
    { initialEntries: ['/elsewhere', '/views/sales.invoice'], initialIndex: 1 },
  );
  const utils = renderIn(<RouterProvider router={router} />, locale);
  return { client, router, ...utils };
}

type User = ReturnType<typeof given>['user'];

const description = () => screen.getAllByLabelText(/^Description/)[0]!;

/** Makes the form dirty: a typed line description. */
async function typeSomething(user: User) {
  await screen.findByRole('heading', { level: 1, name: 'New sales invoice' });
  if (screen.queryAllByLabelText(/^Description/).length === 0) await user.click(screen.getByRole('button', { name: 'Add line' }));
  await user.type(description(), 'Consulting for November');
  await user.tab();
}

async function leaveDialog() {
  const dialog = await screen.findByRole('alertdialog', { name: /Leave without posting\?/ });
  return {
    dialog,
    stay: within(dialog).getByRole('button', { name: 'Stay' }),
    leave: within(dialog).getByRole('button', { name: 'Leave' }),
  };
}

let confirmSpy: ReturnType<typeof vi.spyOn>;
let alertSpy: ReturnType<typeof vi.spyOn>;
beforeEach(() => {
  confirmSpy = vi.spyOn(window, 'confirm').mockReturnValue(true);
  alertSpy = vi.spyOn(window, 'alert').mockImplementation(() => {});
});
afterEach(() => {
  // F17: never a browser dialog (beforeunload is the only browser prompt, and it is not confirm()).
  expect(confirmSpy, 'window.confirm must never be used').not.toHaveBeenCalled();
  expect(alertSpy, 'window.alert must never be used').not.toHaveBeenCalled();
  vi.restoreAllMocks();
  vi.useRealTimers();
});

describe('F12: a dirty invoice asks before a sidebar link', () => {
  it('shows "Leave without posting?" with Stay focused; Stay keeps the form, its values and the URL', async () => {
    const { user, router } = given();
    await typeSomething(user);

    await user.click(screen.getByRole('link', { name: 'Customers' }));

    const { dialog, stay } = await leaveDialog();
    expect(dialog).toHaveTextContent('not been posted');
    await waitFor(() => expect(stay, 'the safe choice has the focus').toHaveFocus());
    await user.click(stay);

    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());
    expect(router.state.location.pathname).toBe('/views/sales.invoice');
    expect(description(), 'nothing typed is lost').toHaveValue('Consulting for November');
    expect(screen.queryByText('Elsewhere page')).not.toBeInTheDocument();
  });

  it('Leave goes on to the page', async () => {
    const { user, router } = given();
    await typeSomething(user);
    await user.click(screen.getByRole('link', { name: 'Customers' }));
    await user.click((await leaveDialog()).leave);
    expect(await screen.findByText('Elsewhere page')).toBeInTheDocument();
    expect(router.state.location.pathname).toBe('/elsewhere');
  });

  it('Estonian: "Lahkuda kinnitamata?" with Jää and Lahku', async () => {
    const { user } = given(fakeClient(), 'et');
    await screen.findByRole('heading', { level: 1, name: 'Uus müügiarve' });
    if (screen.queryAllByLabelText(/^Kirjeldus/).length === 0) await user.click(screen.getByRole('button', { name: 'Lisa rida' }));
    await user.type(screen.getAllByLabelText(/^Kirjeldus/)[0]!, 'Konsultatsioon');
    await user.tab();

    await user.click(screen.getByRole('link', { name: 'Customers' }));

    const dialog = await screen.findByRole('alertdialog', { name: /Lahkuda kinnitamata\?/ });
    expect(within(dialog).getByRole('button', { name: 'Jää' })).toBeInTheDocument();
    expect(within(dialog).getByRole('button', { name: 'Lahku' })).toBeInTheDocument();
  });
});

describe('F13: Back asks too', () => {
  it('Back on a dirty invoice shows the dialog; Stay keeps it', async () => {
    const { user, router } = given();
    await typeSomething(user);

    await user.click(screen.getByRole('button', { name: 'Back' }));

    const { stay } = await leaveDialog();
    await user.click(stay);
    expect(router.state.location.pathname).toBe('/views/sales.invoice');
    expect(description()).toHaveValue('Consulting for November');
  });
});

describe('F14: reload and close ask through beforeunload', () => {
  const unload = () => {
    const event = new Event('beforeunload', { cancelable: true });
    window.dispatchEvent(event);
    return event;
  };

  it('a dirty form cancels beforeunload (the browser asks)', async () => {
    const { user } = given();
    await typeSomething(user);
    expect(unload().defaultPrevented).toBe(true);
  });

  it('a clean form does not', async () => {
    given();
    await screen.findByRole('heading', { level: 1, name: 'New sales invoice' });
    expect(unload().defaultPrevented).toBe(false);
  });

  it('after leaving the form the handler is gone', async () => {
    const { user } = given();
    await typeSomething(user);
    await user.click(screen.getByRole('link', { name: 'Customers' }));
    await user.click((await leaveDialog()).leave);
    await screen.findByText('Elsewhere page');
    expect(unload().defaultPrevented).toBe(false);
  });
});

describe('F15: a Next step button asks before leaving the invoice', () => {
  it('Create currency from a refusal: Stay keeps the invoice, Leave opens the command', async () => {
    const client = fakeClient();
    client.execute.mockResolvedValue(
      refused({
        code: 'finance.currency-unknown',
        message: 'Currency SEK does not exist.',
        field: 'currency',
        rule: 'currency-exists',
        suggestion: { command: 'currency.create', reason: 'Create the currency SEK.' },
      }),
    );
    const { user, router } = given(client);
    await typeSomething(user);
    await user.click(screen.getByRole('button', { name: 'Post sales invoice' }));
    const next = await screen.findByRole('button', { name: 'Create currency' });

    await user.click(next);
    await user.click((await leaveDialog()).stay);
    expect(router.state.location.pathname).toBe('/views/sales.invoice');
    expect(description()).toHaveValue('Consulting for November');

    await user.click(screen.getByRole('button', { name: 'Create currency' }));
    await user.click((await leaveDialog()).leave);
    expect(await screen.findByText('Command page')).toBeInTheDocument();
  });
});

describe('F16: a clean or committed form never asks', () => {
  it('F16 + F18: opened with only today\'s posting date, a link leaves at once', async () => {
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(new Date('2026-11-10T12:00:00Z'));
    const { user } = given();
    await screen.findByRole('heading', { level: 1, name: 'New sales invoice' });
    expect(screen.getByLabelText(/^Posting date/), 'F18: the default is today').toHaveValue(formatDate('2026-11-10', 'en'));

    await user.click(screen.getByRole('link', { name: 'Customers' }));

    expect(await screen.findByText('Elsewhere page')).toBeInTheDocument();
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument();
  });

  it('after a committed post, a link leaves at once', async () => {
    const client = fakeClient();
    client.execute.mockResolvedValue(result({ status: 'committed', numbers: [{ series: 'SI', number: 'SI-7', preview: false }] }));
    const { user } = given(client);
    await typeSomething(user);
    await user.click(screen.getByRole('button', { name: 'Post sales invoice' }));
    await screen.findByText(/SI-7/);

    await user.click(screen.getByRole('link', { name: 'Customers' }));

    expect(await screen.findByText('Elsewhere page')).toBeInTheDocument();
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument();
  });
});
