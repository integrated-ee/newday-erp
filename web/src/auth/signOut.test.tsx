import { screen, waitFor } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router';
import { User, UserManager } from 'oidc-client-ts';
import { renderIn } from '../test/render';
import { OidcAuthService, type AuthService, type AuthUser } from './auth';
import { AuthProvider, RequireAuth, useAuth } from './AuthProvider';

// Spec form-usability F1, F2 (#235): Sign out did nothing visible. oidc-client-ts's signoutRedirect threw
// "No end session endpoint" (the token service published none), the rejection skipped the navigation, and
// the app kept showing "Dev Accountant". Sign out must end the server session when the token service can,
// and must always end the web session and show Sign in.

const AUTHORITY = 'https://id.test';
const CLIENT_ID = 'newday-web';
const USER_KEY = `oidc.user:${AUTHORITY}:${CLIENT_ID}`;

const settings = {
  authority: AUTHORITY,
  clientId: CLIENT_ID,
  scope: 'openid offline_access',
  redirectUri: 'http://localhost:5173/signin-callback',
  postLogoutRedirectUri: 'http://localhost:5173/',
};

function discovery(withEndSession: boolean) {
  return {
    issuer: `${AUTHORITY}/`,
    authorization_endpoint: `${AUTHORITY}/connect/authorize`,
    token_endpoint: `${AUTHORITY}/connect/token`,
    jwks_uri: `${AUTHORITY}/.well-known/jwks`,
    ...(withEndSession ? { end_session_endpoint: `${AUTHORITY}/connect/endsession` } : {}),
  };
}

function stubDiscovery(withEndSession: boolean) {
  const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
    const url = String(input instanceof Request ? input.url : input);
    if (url.includes('/.well-known/openid-configuration')) {
      return new Response(JSON.stringify(discovery(withEndSession)), { status: 200, headers: { 'Content-Type': 'application/json' } });
    }
    return new Response('not found', { status: 404 });
  });
  vi.stubGlobal('fetch', fetchMock);
  return fetchMock;
}

/** A signed-in OIDC user in session storage, where OidcAuthService keeps it. */
function storeSignedInUser() {
  const user = new User({
    access_token: 'tok',
    id_token: 'id.tok.en',
    token_type: 'Bearer',
    scope: 'openid',
    expires_at: Math.floor(Date.now() / 1000) + 600,
    profile: { iss: `${AUTHORITY}/`, aud: CLIENT_ID, sub: 'p-1', name: 'Dev Accountant', exp: 4102444800, iat: 1700000000 } as User['profile'],
  });
  window.sessionStorage.setItem(USER_KEY, user.toStorageString());
}

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('OidcAuthService.signOut (F1, F2)', () => {
  it('F2: without an end-session endpoint it resolves, and the user is gone', async () => {
    // [SCENARIO] F2: the QA case. The promise must not reject (it skipped the navigation to Sign in).
    stubDiscovery(false);
    storeSignedInUser();
    const service = new OidcAuthService(settings);
    expect(await service.getUser(), 'precondition: signed in').not.toBeNull();

    await expect(service.signOut(), 'sign out must not reject when the server has no end-session endpoint').resolves.toBeUndefined();

    expect(await service.getUser(), 'the web session must be ended').toBeNull();
    expect(window.sessionStorage.getItem(USER_KEY), 'the stored tokens must be removed').toBeNull();
  });

  it('F1: with an end-session endpoint it sends the browser there (the server session ends too)', async () => {
    // [SCENARIO] F1: a shared computer: removing only the browser's tokens leaves the token service's cookie,
    // and the next "Sign in" gets in without a password. The redirect ends that session.
    stubDiscovery(true);
    storeSignedInUser();
    const redirect = vi.spyOn(UserManager.prototype, 'signoutRedirect').mockResolvedValue(undefined);
    const service = new OidcAuthService(settings);

    await service.signOut();

    expect(redirect, 'the browser must be sent to the end-session endpoint').toHaveBeenCalledTimes(1);
  });

  it('F2: a failing end-session redirect still ends the web session', async () => {
    // [SCENARIO] F2: the token service is down or refuses; the person must still be signed out here.
    stubDiscovery(true);
    storeSignedInUser();
    vi.spyOn(UserManager.prototype, 'signoutRedirect').mockRejectedValue(new Error('network down'));
    const service = new OidcAuthService(settings);

    await expect(service.signOut()).resolves.toBeUndefined();
    expect(await service.getUser()).toBeNull();
  });
});

describe('AuthProvider: Sign out always shows Sign in (F2)', () => {
  function fakeService(signOut: () => Promise<void>): AuthService {
    const user: AuthUser = { id: 'p-1', name: 'Dev Accountant', email: 'accountant@dev', tenant: 'dev', scopes: [], accessToken: 't' };
    let signedIn = true;
    return {
      kind: 'oidc',
      getUser: async () => (signedIn ? user : null),
      signIn: async () => {},
      completeSignIn: async () => '/',
      signOut: async () => {
        signedIn = false;
        await signOut();
      },
    };
  }

  function Home() {
    const { user, signOut } = useAuth();
    return (
      <>
        <p>Signed in as {user?.name}</p>
        <button type="button" onClick={() => void signOut()}>
          Sign out
        </button>
      </>
    );
  }

  it('a rejected service sign-out still signs the person out here: the protected page gives way to Sign in', async () => {
    // [SCENARIO] F2: the AppFrame calls signOut().then(navigate('/signin')); a rejection left the app looking
    // signed in. useAuth().signOut must end the web session even when the service fails, and must not reject.
    const unhandled = vi.fn();
    window.addEventListener('unhandledrejection', unhandled);
    const service = fakeService(() => Promise.reject(new Error('No end session endpoint')));
    const { user } = renderIn(
      <AuthProvider service={service}>
        <MemoryRouter initialEntries={['/']}>
          <Routes>
            <Route path="/signin" element={<p>Sign-in page</p>} />
            <Route
              path="/"
              element={
                <RequireAuth>
                  <Home />
                </RequireAuth>
              }
            />
          </Routes>
        </MemoryRouter>
      </AuthProvider>,
    );
    expect(await screen.findByText('Signed in as Dev Accountant')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Sign out' }));

    expect(await screen.findByText('Sign-in page'), 'Sign out must show the sign-in page at once').toBeInTheDocument();
    expect(screen.queryByText(/Signed in as/)).not.toBeInTheDocument();
    await waitFor(() => expect(unhandled, 'no uncaught error').not.toHaveBeenCalled());
    window.removeEventListener('unhandledrejection', unhandled);
  });
});
