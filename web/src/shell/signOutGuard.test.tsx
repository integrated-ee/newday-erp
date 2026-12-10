import { screen, waitFor, within } from '@testing-library/react';
import { createMemoryRouter, Link, Outlet, RouterProvider } from 'react-router';
import type { AuthService, AuthUser } from '../auth/auth';
import { AuthProvider, RequireAuth, SignOutPage, useAuth } from '../auth/AuthProvider';
import { contractCatalog, customerCreate, fakeClient, salesPostInvoice } from '../test/fixtures';
import { renderIn } from '../test/render';
import type { ViewDefinition } from '../views/viewDefinition';
import { ViewPage } from './pages';
import type { Session } from './session';

// Review of PR #257, M4: Sign out goes to /signout first, so a dirty form asks in the app before it is thrown
// away, and the form is gone (no beforeunload prompt) before the browser leaves for the token service. A
// rejected token (401) only signs in again here: no end-session, no revocation. And after Stay, the cursor is
// back in the field that was being edited.

const session: { value: Session | null } = { value: null };
vi.mock('./session', () => ({ useSession: () => session.value }));

const invoiceView: ViewDefinition = {
  id: 'sales.invoice',
  version: 1,
  kind: 'form',
  title: { en: 'New sales invoice', et: 'Uus müügiarve' },
  command: 'sales.post-invoice',
};

function fakeAuth() {
  const user: AuthUser = { id: 'p-1', name: 'Dev Accountant', email: 'accountant@dev', tenant: 'dev', scopes: [], accessToken: 't' };
  let signedIn = true;
  const service = {
    kind: 'oidc' as const,
    getUser: vi.fn(async () => (signedIn ? user : null)),
    signIn: vi.fn(async () => {}),
    completeSignIn: vi.fn(async () => '/'),
    signOut: vi.fn(async () => {
      signedIn = false;
    }),
    forget: vi.fn(async () => {
      signedIn = false;
    }),
  } satisfies AuthService;
  return service;
}

function Frame() {
  const { signInAgain } = useAuth();
  return (
    <>
      <nav>
        <Link to="/signout">Sign out</Link>
        <button type="button" onClick={() => void signInAgain()}>
          Expired
        </button>
      </nav>
      <Outlet />
    </>
  );
}

function given() {
  session.value = {
    client: fakeClient(),
    catalog: { ...contractCatalog, commands: [customerCreate, salesPostInvoice] },
    views: [invoiceView],
    companies: [],
    company: { id: 'c1', name: 'Demo OÜ', baseCurrency: 'EUR' },
    switchCompany: () => {},
    commandLabel: (name) => name,
  };
  const service = fakeAuth();
  const router = createMemoryRouter(
    [
      { path: '/signin', element: <p>Sign-in page</p> },
      { path: '/signout', element: <SignOutPage /> },
      {
        element: (
          <RequireAuth>
            <Frame />
          </RequireAuth>
        ),
        children: [{ path: '/views/:id', element: <ViewPage /> }],
      },
    ],
    { initialEntries: ['/views/sales.invoice'] },
  );
  const utils = renderIn(
    <AuthProvider service={service}>
      <RouterProvider router={router} />
    </AuthProvider>,
  );
  return { service, router, ...utils };
}

async function typeDescription(user: ReturnType<typeof given>['user']) {
  await screen.findByRole('heading', { level: 1, name: 'New sales invoice' });
  const description = screen.getAllByLabelText(/^Description/)[0]!;
  await user.type(description, 'Consulting');
  return description;
}

const unload = () => {
  const event = new Event('beforeunload', { cancelable: true });
  window.dispatchEvent(event);
  return event;
};

describe('Sign out from a dirty form (M4)', () => {
  it('asks first; Stay keeps the form and does not sign out, and the cursor is back in the field', async () => {
    const { user, service, router } = given();
    const description = await typeDescription(user);

    await user.click(screen.getByRole('link', { name: 'Sign out' }));
    const dialog = await screen.findByRole('alertdialog', { name: /Leave without posting\?/ });
    await user.click(within(dialog).getByRole('button', { name: 'Stay' }));

    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());
    expect(router.state.location.pathname).toBe('/views/sales.invoice');
    expect(service.signOut).not.toHaveBeenCalled();
    await waitFor(() => expect(description, 'Stay puts the cursor back where it was').toHaveFocus());
  });

  it('Leave signs out at the token service and shows Sign in; no beforeunload prompt is left behind', async () => {
    const { user, service } = given();
    await typeDescription(user);

    await user.click(screen.getByRole('link', { name: 'Sign out' }));
    await user.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Leave' }));

    expect(await screen.findByText('Sign-in page')).toBeInTheDocument();
    expect(service.signOut).toHaveBeenCalledTimes(1);
    expect(unload().defaultPrevented, 'the form is gone before the browser leaves').toBe(false);
  });
});

describe('A rejected token signs in again here only (M4)', () => {
  it('forgets the local tokens and shows Sign in, without ending the server session or revoking', async () => {
    const { user, service } = given();
    await screen.findByRole('heading', { level: 1, name: 'New sales invoice' });

    await user.click(screen.getByRole('button', { name: 'Expired' }));

    expect(await screen.findByText('Sign-in page')).toBeInTheDocument();
    expect(service.forget).toHaveBeenCalledTimes(1);
    expect(service.signOut).not.toHaveBeenCalled();
  });
});
