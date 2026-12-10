import { screen, waitFor } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router';
import { en, et } from '../i18n/messages';
import { renderIn } from '../test/render';
import type { AuthService, AuthUser } from './auth';
import { AuthCallback, AuthProvider, SignInPage } from './AuthProvider';
import { DEV_USERS } from './devUsers';

// docs/specs/slice-2/identity.md, I60: the web app's sign-in against the real token service (OIDC, not the mock).
// The person picks "Sign in with Microsoft" on the token service's page, so the web screen has one button. When
// the token service answers the callback with access_denied (signed in, but no access to this tenant: not invited,
// revoked), the screen says so and how to get access, instead of a bare "Sign-in failed."

function oidcService(overrides: Partial<AuthService> = {}): AuthService {
  return {
    kind: 'oidc',
    getUser: vi.fn(async (): Promise<AuthUser | null> => null),
    signIn: vi.fn(async () => undefined),
    completeSignIn: vi.fn(async () => '/'),
    signOut: vi.fn(async () => undefined),
    ...overrides,
  };
}

function renderAt(path: string, service: AuthService, state?: unknown, locale: 'en' | 'et' = 'en') {
  return renderIn(
    <AuthProvider service={service}>
      <MemoryRouter initialEntries={[{ pathname: path, state }]}>
        <Routes>
          <Route path="/signin" element={<SignInPage />} />
          <Route path="/signin-callback" element={<AuthCallback />} />
          <Route path="*" element={<p>home</p>} />
        </Routes>
      </MemoryRouter>
    </AuthProvider>,
    locale,
  );
}

/** What oidc-client-ts rejects signinRedirectCallback with: an ErrorResponse carrying the OAuth error code. */
function oauthError(code: string): Error {
  return Object.assign(new Error(code), { error: code });
}

const noAccess = (messages: Record<string, string>) => messages['auth.noAccess'];

describe('the OIDC sign-in screen', () => {
  it('has one sign-in button that starts the redirect with the page to return to, and no dev users', async () => {
    const service = oidcService();
    const { user } = renderAt('/signin', service, { returnTo: '/views/sales.invoice-list' });

    const button = await screen.findByRole('button', { name: en['auth.signIn'] });
    for (const dev of DEV_USERS) expect(screen.queryByText(dev.email)).toBeNull();
    await user.click(button);

    expect(service.signIn).toHaveBeenCalledWith(expect.objectContaining({ returnTo: '/views/sales.invoice-list' }));
  });

  it('never passes a return address off this site to the redirect', async () => {
    const service = oidcService();
    const { user } = renderAt('/signin', service, { returnTo: '//evil.example/' });

    await user.click(await screen.findByRole('button', { name: en['auth.signIn'] }));

    expect(service.signIn).toHaveBeenCalledWith(expect.objectContaining({ returnTo: '/' }));
  });
});

describe('the sign-in callback screen', () => {
  it('has the no-access message in English and Estonian', () => {
    expect(noAccess(en), 'en must have auth.noAccess').toBeTruthy();
    expect(noAccess(et as Record<string, string>), 'et must have auth.noAccess').toBeTruthy();
    expect(noAccess(en)).not.toBe(en['auth.failed']);
  });

  it('says the account has no access when the token service answers access_denied', async () => {
    const service = oidcService({ completeSignIn: vi.fn(async () => Promise.reject(oauthError('access_denied'))) });
    renderAt('/signin-callback', service);

    const alert = await screen.findByRole('alert');

    expect(noAccess(en), 'en must have auth.noAccess').toBeTruthy();
    expect(alert).toHaveTextContent(noAccess(en)!);
    expect(alert).not.toHaveTextContent(en['auth.failed']);
    expect(screen.getByRole('link', { name: en['auth.signIn'] })).toHaveAttribute('href', '/signin');
  });

  it('says it in Estonian too', async () => {
    const service = oidcService({ completeSignIn: vi.fn(async () => Promise.reject(oauthError('access_denied'))) });
    renderAt('/signin-callback', service, undefined, 'et');

    const alert = await screen.findByRole('alert');

    expect(noAccess(et as Record<string, string>), 'et must have auth.noAccess').toBeTruthy();
    expect(alert).toHaveTextContent(noAccess(et as Record<string, string>)!);
  });

  it('keeps "Sign-in failed." for any other error', async () => {
    const service = oidcService({ completeSignIn: vi.fn(async () => Promise.reject(oauthError('invalid_request'))) });
    renderAt('/signin-callback', service);

    const alert = await screen.findByRole('alert');

    expect(alert).toHaveTextContent(en['auth.failed']);
    await waitFor(() => expect(service.completeSignIn).toHaveBeenCalledTimes(1));
  });
});
