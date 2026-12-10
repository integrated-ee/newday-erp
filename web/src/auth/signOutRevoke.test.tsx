import { User, UserManager } from 'oidc-client-ts';
import { OidcAuthService } from './auth';

// Spec form-usability, open question 8 (decided: yes): Sign out also revokes the refresh token. Ending the
// token service's session does not end a 30-day refresh token; a copy of it (a shared computer, a stolen
// session storage) would otherwise keep getting access tokens after the person signed out.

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

function stubTokenService(revocation: 'ok' | 'down') {
  const calls: { url: string; body: string }[] = [];
  const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input instanceof Request ? input.url : input);
    if (url.includes('/.well-known/openid-configuration')) {
      return Response.json({
        issuer: `${AUTHORITY}/`,
        authorization_endpoint: `${AUTHORITY}/connect/authorize`,
        token_endpoint: `${AUTHORITY}/connect/token`,
        revocation_endpoint: `${AUTHORITY}/connect/revocation`,
        end_session_endpoint: `${AUTHORITY}/connect/endsession`,
        jwks_uri: `${AUTHORITY}/.well-known/jwks`,
      });
    }
    if (url.endsWith('/connect/revocation')) {
      calls.push({ url, body: String(init?.body ?? '') });
      return revocation === 'ok' ? new Response(null, { status: 200 }) : Promise.reject(new TypeError('network down'));
    }
    return new Response('not found', { status: 404 });
  });
  vi.stubGlobal('fetch', fetchMock);
  return calls;
}

function storeSignedInUser() {
  const user = new User({
    access_token: 'tok',
    refresh_token: 'refresh-123',
    id_token: 'id.tok.en',
    token_type: 'Bearer',
    scope: 'openid offline_access',
    expires_at: Math.floor(Date.now() / 1000) + 600,
    profile: { iss: `${AUTHORITY}/`, aud: CLIENT_ID, sub: 'p-1', exp: 4102444800, iat: 1700000000 } as User['profile'],
  });
  window.sessionStorage.setItem(USER_KEY, user.toStorageString());
}

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  window.sessionStorage.clear();
});

describe('OidcAuthService.signOut revokes the refresh token (open question 8)', () => {
  it('posts the refresh token to the revocation endpoint before ending the session', async () => {
    const revocations = stubTokenService('ok');
    storeSignedInUser();
    const redirect = vi.spyOn(UserManager.prototype, 'signoutRedirect').mockResolvedValue(undefined);

    await new OidcAuthService(settings).signOut();

    expect(revocations, 'one revocation call').toHaveLength(1);
    const body = new URLSearchParams(revocations[0]!.body);
    expect(body.get('token')).toBe('refresh-123');
    expect(body.get('token_type_hint')).toBe('refresh_token');
    expect(body.get('client_id')).toBe(CLIENT_ID);
    expect(redirect, 'the server session ends too').toHaveBeenCalledTimes(1);
    expect(redirect.mock.calls[0]![0]?.id_token_hint, 'the end-session request names the session').toBe('id.tok.en');
  });

  it('a failed revocation still signs out', async () => {
    stubTokenService('down');
    storeSignedInUser();
    vi.spyOn(UserManager.prototype, 'signoutRedirect').mockResolvedValue(undefined);
    const service = new OidcAuthService(settings);

    await expect(service.signOut()).resolves.toBeUndefined();
    expect(await service.getUser()).toBeNull();
  });
});
