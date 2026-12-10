import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { OidcClient, type SigninRequest } from 'oidc-client-ts';
import { loadConfig } from '../config';
import { OidcAuthService } from './auth';

// docs/specs/ui-permissions.md section 4, U86-U89 and U92 (#346): the web app asks the token service for exactly the
// scopes it advertises in its discovery document (`scopes_supported`, generated from the server's scope catalogue), so a
// new scope never needs a web change. `VITE_OIDC_SCOPE` still overrides; empty counts as not set. A discovery document
// without `scopes_supported` (or with an empty one) gives `openid profile offline_access`.
//
// Supersedes the hand-kept list pinned by identity I48 (this file's earlier tests), email E46, inbound-channels IN54,
// payments open question 13 and purchases P52 (config.*.test.ts and the P52 block of realContracts.purchases.test.ts).
//
// Seam: the app's own composition, `new OidcAuthService(loadConfig().oidc)` as App.tsx builds it, then `signIn()`. The
// discovery fetch is stubbed (oidc-client-ts reads it with `fetch`), and the authorization request is read where
// oidc-client-ts builds it (`OidcClient.createSigninRequest`, called through), before the browser would navigate.

const AUTHORITY = 'https://id.test';
const FALLBACK = 'openid profile offline_access';

type Discovery = { scopes_supported?: unknown };

/** Stubs the token service: its discovery document, with or without `scopes_supported`. Records discovery reads. */
function stubTokenService(discovery: Discovery) {
  const reads: string[] = [];
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input instanceof Request ? input.url : input);
      if (url.includes('/.well-known/openid-configuration')) {
        reads.push(url);
        return Response.json({
          issuer: `${AUTHORITY}/`,
          authorization_endpoint: `${AUTHORITY}/connect/authorize`,
          token_endpoint: `${AUTHORITY}/connect/token`,
          end_session_endpoint: `${AUTHORITY}/connect/endsession`,
          jwks_uri: `${AUTHORITY}/.well-known/jwks`,
          response_types_supported: ['code'],
          ...discovery,
        });
      }
      return new Response('not found', { status: 404 });
    }),
  );
  return reads;
}

/** Captures the authorization requests oidc-client-ts builds, calling the real builder. */
function captureSigninRequests() {
  const built: SigninRequest[] = [];
  const original = OidcClient.prototype.createSigninRequest;
  vi.spyOn(OidcClient.prototype, 'createSigninRequest').mockImplementation(async function (this: OidcClient, args) {
    const request = await original.call(this, args);
    built.push(request);
    return request;
  });
  return built;
}

/**
 * Starts the app's sign-in and answers the `scope` parameter of the authorization request it sends the browser to.
 * The redirect itself never completes in jsdom, so the sign-in promise is not awaited.
 */
async function requestedScope(): Promise<string | null> {
  const built = captureSigninRequests();
  const auth = new OidcAuthService(loadConfig().oidc);
  let failure: unknown;
  void auth.signIn({ returnTo: '/' }).catch((error: unknown) => {
    failure = error;
  });
  await vi.waitFor(() => {
    expect(failure, 'the sign-in must not fail before it redirects').toBeUndefined();
    expect(built, 'the sign-in builds one authorization request').toHaveLength(1);
  });
  const url = new URL(built[0]!.url);
  expect(url.origin + url.pathname, 'the request goes to the advertised authorization endpoint').toBe(`${AUTHORITY}/connect/authorize`);
  return url.searchParams.get('scope');
}

beforeEach(() => {
  vi.stubEnv('VITE_OIDC_AUTHORITY', AUTHORITY);
  vi.stubEnv('VITE_OIDC_CLIENT_ID', 'newday-web');
  // Not set, whatever the developer's shell or .env says.
  vi.stubEnv('VITE_OIDC_SCOPE', undefined);
});

afterEach(() => {
  vi.unstubAllEnvs();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  window.sessionStorage.clear();
});

describe('U86 without an override the web app asks for exactly the advertised scopes', () => {
  it('the sign-in request carries scopes_supported in the advertised order', async () => {
    // Scopes the old hand-kept list lacked (project.write, time.write, ledger.post, approval.decide) and one no web
    // build has ever heard of: a new scope in the catalogue must reach the token without a web change.
    const advertised = ['openid', 'profile', 'offline_access', 'project.write', 'time.write', 'ledger.post', 'approval.decide', 'brand-new.write'];
    stubTokenService({ scopes_supported: advertised });

    expect(await requestedScope()).toBe(advertised.join(' '));
  });

  it('a scope the document lists twice is asked for once, at its first place', async () => {
    stubTokenService({ scopes_supported: ['openid', 'setup.admin', 'profile', 'setup.admin', 'offline_access', 'openid', 'reporting.read'] });

    expect(await requestedScope()).toBe('openid setup.admin profile offline_access reporting.read');
  });

  it('asks only for what is advertised: nothing from a hand-kept list is added', async () => {
    // A token service advertising little (an older server): the web app must not add customer.write, sales.post, ...
    // which this server would refuse as unknown scopes.
    stubTokenService({ scopes_supported: ['openid', 'offline_access', 'customer.write'] });

    expect(await requestedScope()).toBe('openid offline_access customer.write');
  });

  it('reads the scopes from the discovery document of the configured authority', async () => {
    const reads = stubTokenService({ scopes_supported: ['openid', 'ledger.post'] });

    expect(await requestedScope()).toBe('openid ledger.post');
    expect(reads.length, 'discovery is read for the sign-in').toBeGreaterThanOrEqual(1);
    expect(reads.every((url) => url.startsWith(`${AUTHORITY}/.well-known/openid-configuration`)), 'only the configured token service is asked').toBe(true);
  });
});

describe('U87 VITE_OIDC_SCOPE overrides the advertised scopes', () => {
  it('the sign-in request carries exactly the override', async () => {
    vi.stubEnv('VITE_OIDC_SCOPE', 'openid customer.write sales.post');
    stubTokenService({ scopes_supported: ['openid', 'profile', 'offline_access', 'customer.write', 'sales.post', 'setup.admin', 'ledger.post'] });

    expect(await requestedScope()).toBe('openid customer.write sales.post');
  });

  it('the override wins even when discovery advertises nothing', async () => {
    vi.stubEnv('VITE_OIDC_SCOPE', 'openid ledger.post');
    stubTokenService({});

    expect(await requestedScope()).toBe('openid ledger.post');
  });
});

describe('U88 an empty VITE_OIDC_SCOPE counts as not set', () => {
  // The web Dockerfile declares `ARG VITE_OIDC_SCOPE` and `ENV VITE_OIDC_SCOPE=$VITE_OIDC_SCOPE`, so an image built
  // without the build argument has it set to the empty string.
  it.each([
    ['empty', ''],
    ['only spaces', '   '],
  ])('%s: the advertised scopes are asked for', async (_label, value) => {
    vi.stubEnv('VITE_OIDC_SCOPE', value);
    stubTokenService({ scopes_supported: ['openid', 'profile', 'offline_access', 'contract.write'] });

    expect(await requestedScope()).toBe('openid profile offline_access contract.write');
  });
});

describe('U89 discovery without scopes_supported falls back to the OpenID scopes', () => {
  it.each([
    ['no scopes_supported', {}],
    ['an empty scopes_supported', { scopes_supported: [] }],
  ])('%s: the request asks for openid profile offline_access', async (_label, discovery) => {
    stubTokenService(discovery);

    expect(await requestedScope()).toBe(FALLBACK);
  });
});

describe('U92 the deployed dev web app asks for the advertised scopes too', () => {
  it('the dev image build passes no VITE_OIDC_SCOPE override', () => {
    // infra/dev/build-images.sh builds the web image for the dev environment. A scope list there is a second hand-kept
    // list: the deployed app would again miss every scope added after it.
    const script = readFileSync(resolve(process.cwd(), '../infra/dev/build-images.sh'), 'utf-8');

    expect(script).not.toMatch(/VITE_OIDC_SCOPE/);
  });
});
