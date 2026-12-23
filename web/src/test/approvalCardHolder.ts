import type { AuthUser } from '../auth/auth';
import type { Session } from '../shell/session';

/** What the mocked session and sign-in of the approval card's tests answer; its own module, so a `vi.mock` factory can read it. */
export const holder: { session: Session; user: AuthUser } = {
  session: undefined as never,
  user: { id: 'p-peeter', name: 'Peeter Pirn', email: 'peeter@example.com', tenant: 'dev', scopes: ['approval.decide'], accessToken: 'dev:peeter' },
};
