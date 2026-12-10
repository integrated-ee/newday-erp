import { UserManager, WebStorageStateStore, type User } from 'oidc-client-ts';
import { DEV_USERS } from './devUsers';

export { DEV_USERS } from './devUsers';

/** True for a path on this site ("/x"); false for "//host", "/\host" and absolute URLs (open redirects). */
export function isLocalPath(path: unknown): path is string {
  return typeof path === 'string' && path.startsWith('/') && !path.startsWith('//') && !path.startsWith('/\\');
}

/** The signed-in person (or, later, an agent acting for one). */
export interface AuthUser {
  /** The principal id (the token's subject); resolves to a name through GET /principals/{id}. */
  id: string;
  /** The display name; empty when the token carries none. */
  name: string;
  /** The email; empty when the token carries none (never the subject). */
  email: string;
  tenant: string;
  scopes: string[];
  accessToken: string;
}

/** Sign-in for the web app. `OidcAuthService` is the real one; `DevAuthService` serves the mock. */
export interface AuthService {
  readonly kind: 'oidc' | 'dev';
  getUser(): Promise<AuthUser | null>;
  /** Starts sign-in. OIDC redirects away; dev sign-in signs in `username` at once. */
  signIn(options?: { username?: string; returnTo?: string }): Promise<void>;
  /** Completes the authorization-code redirect; returns where to go next. */
  completeSignIn(url: string): Promise<string>;
  signOut(): Promise<void>;
  /**
   * Forgets the tokens in this browser only (the API answered 401): no end-session, no revocation, so the
   * person signs in again and comes back where they were.
   */
  forget?(): Promise<void>;
}

export interface OidcSettings {
  authority: string;
  clientId: string;
  /**
   * The scopes to ask for, space-separated. Absent: the scopes the token service advertises in its discovery document
   * (`scopes_supported`), see `requestedScope`.
   */
  scope?: string | undefined;
  redirectUri: string;
  postLogoutRedirectUri: string;
}

function claim(user: User, name: string): string | undefined {
  const value = (user.profile as Record<string, unknown>)[name];
  return typeof value === 'string' ? value : undefined;
}

/** The signed-in user of an OIDC session. The subject is an id, never shown as a name or an email. */
export function toAuthUser(user: User): AuthUser {
  return {
    id: user.profile.sub,
    name: user.profile.name ?? user.profile.preferred_username ?? user.profile.email ?? '',
    email: user.profile.email ?? '',
    tenant: claim(user, 'nd_tenant') ?? claim(user, 'tenant') ?? '',
    scopes: (user.scope ?? '').split(' ').filter(Boolean),
    accessToken: user.access_token,
  };
}

/** What the web app asks for when the token service advertises no scopes: enough to sign in (spec ui-permissions U89). */
export const FALLBACK_SCOPE = 'openid profile offline_access';

/**
 * The scope of a sign-in without a configured one (spec ui-permissions U86, U89; open questions 11, 13, 14): exactly the
 * discovery document's `scopes_supported`, in its order, each once, nothing added. A document without the list, or with
 * an empty one, gives `FALLBACK_SCOPE`.
 */
export function advertisedScope(scopesSupported: unknown): string {
  const scopes = Array.isArray(scopesSupported)
    ? [...new Set(scopesSupported.filter((s): s is string => typeof s === 'string').map((s) => s.trim()).filter(Boolean))]
    : [];
  return scopes.length > 0 ? scopes.join(' ') : FALLBACK_SCOPE;
}

/**
 * OpenID Connect authorization code flow with PKCE against our token service (OpenIddict, #46).
 * oidc-client-ts always uses PKCE for the code flow. Tokens live in session storage, so they end
 * with the browser tab.
 */
export class OidcAuthService implements AuthService {
  readonly kind = 'oidc' as const;
  private readonly manager: UserManager;
  private readonly scope: string | undefined;

  constructor(settings: OidcSettings) {
    this.scope = settings.scope?.trim() || undefined;
    this.manager = new UserManager({
      authority: settings.authority,
      client_id: settings.clientId,
      redirect_uri: settings.redirectUri,
      post_logout_redirect_uri: settings.postLogoutRedirectUri,
      response_type: 'code',
      // Only a default: every sign-in passes its scope (`requestedScope`). Refresh sends the scope the token service
      // granted (the stored user's), never this one.
      scope: this.scope ?? FALLBACK_SCOPE,
      automaticSilentRenew: true,
      userStore: new WebStorageStateStore({ store: window.sessionStorage }),
    });
  }

  async getUser(): Promise<AuthUser | null> {
    const user = await this.manager.getUser();
    return user && !user.expired ? toAuthUser(user) : null;
  }

  async signIn(options?: { returnTo?: string }): Promise<void> {
    const scope = await this.requestedScope();
    await this.manager.signinRedirect({ scope, state: { returnTo: options?.returnTo ?? '/' } });
  }

  /** The configured scope when there is one; otherwise what the token service advertises (read from its discovery document). */
  private async requestedScope(): Promise<string> {
    if (this.scope) return this.scope;
    const metadata = await this.manager.metadataService.getMetadata();
    return advertisedScope((metadata as { scopes_supported?: unknown }).scopes_supported);
  }

  async completeSignIn(url: string): Promise<string> {
    const user = await this.manager.signinRedirectCallback(url);
    const state = user.state as { returnTo?: string } | undefined;
    return isLocalPath(state?.returnTo) ? state!.returnTo! : '/';
  }

  /**
   * Ends the session here and at the token service (#235, spec form-usability F1, F2): revokes the refresh
   * token, removes the stored tokens, then sends the browser to the end-session endpoint when the token
   * service has one, which ends its session cookie and comes back to the site root. Never rejects: whatever
   * fails on the server side, the person is signed out here.
   */
  async forget(): Promise<void> {
    await this.manager.removeUser().catch(() => undefined);
  }

  async signOut(): Promise<void> {
    const user = await this.manager.getUser().catch(() => null);
    if (user?.refresh_token) {
      // A refresh token lives 30 days; signing out must not leave one that still works (open question 8).
      await this.manager.revokeTokens(['refresh_token']).catch(() => undefined);
    }
    const endSession = await this.manager.metadataService.getEndSessionEndpoint().catch(() => undefined);
    await this.manager.removeUser().catch(() => undefined);
    if (!endSession) return;
    try {
      await this.manager.signoutRedirect({ id_token_hint: user?.id_token });
    } catch {
      // The token service is down or refused: the web session is already gone.
    }
  }
}

const DEV_KEY = 'newday.dev-user';

/** Development sign-in for the mock API: pick a seeded user; the token is "dev:<email>". Never used against a real server. */
export class DevAuthService implements AuthService {
  readonly kind = 'dev' as const;

  async getUser(): Promise<AuthUser | null> {
    const email = window.sessionStorage.getItem(DEV_KEY);
    const user = DEV_USERS.find((u) => u.email === email);
    return user ? { id: user.email, name: user.name, email: user.email, tenant: 'dev', scopes: [...user.scopes], accessToken: `dev:${user.email}` } : null;
  }

  async signIn(options?: { username?: string }): Promise<void> {
    const user = DEV_USERS.find((u) => u.email === options?.username) ?? DEV_USERS[0]!;
    window.sessionStorage.setItem(DEV_KEY, user.email);
  }

  async completeSignIn(): Promise<string> {
    return '/';
  }

  async signOut(): Promise<void> {
    window.sessionStorage.removeItem(DEV_KEY);
  }

  async forget(): Promise<void> {
    window.sessionStorage.removeItem(DEV_KEY);
  }
}
