import type { OidcSettings } from './auth/auth';

declare const __NEWDAY_MOCK__: boolean;

/** Runtime configuration, from Vite env variables (set by Aspire or a local `.env.local`). */
export interface AppConfig {
  /** True when the Vite server serves the mock API (`npm run dev:mock`). */
  mock: boolean;
  apiBaseUrl: string;
  oidc: OidcSettings;
}

export function loadConfig(): AppConfig {
  const env = import.meta.env;
  const origin = window.location.origin;
  return {
    mock: typeof __NEWDAY_MOCK__ !== 'undefined' && __NEWDAY_MOCK__,
    apiBaseUrl: env.VITE_API_BASE_URL ?? '/api',
    oidc: {
      authority: env.VITE_OIDC_AUTHORITY ?? 'http://localhost:5180',
      clientId: env.VITE_OIDC_CLIENT_ID ?? 'newday-web',
      // Not set (or blank): the web app asks for the scopes the token service advertises in its discovery document
      // (spec ui-permissions U86-U89); the token service grants only those the user's roles reach. A deployment may
      // pin a narrower set with VITE_OIDC_SCOPE.
      scope: env.VITE_OIDC_SCOPE?.trim() || undefined,
      // The token service registers this redirect for the client newday-web (#46).
      redirectUri: `${origin}/signin-callback`,
      postLogoutRedirectUri: `${origin}/`,
    },
  };
}
