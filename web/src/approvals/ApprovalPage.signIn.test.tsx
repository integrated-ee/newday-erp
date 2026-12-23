import { screen, waitFor } from '@testing-library/react';
import { MemoryRouter, Route, Routes, useLocation } from 'react-router';
import type { AuthService, AuthUser } from '../auth/auth';
import { AuthProvider, RequireAuth, SignInPage } from '../auth/AuthProvider';
import { SessionProvider } from '../shell/session';
import { ApprovalCardServer, R1 } from '../test/approvalCardServer';
import { cardPath, COMPANY, H, location, part, ready } from '../test/approvalCardPage';
import { renderIn } from '../test/render';
import { ApprovalPage } from './pages';

/*
 * Spec docs/specs/approval-review-card.md, increment A2, RV55 (#116), with the app's own sign-in and session: the token has
 * expired when *Approve* is pressed.
 */

const CONTRACTS = {
  version: '1',
  commands: ['approval.approve', 'approval.reject'].map((name) => ({ name, module: 'approval', labels: { en: name, et: name }, hints: {}, fields: [{ path: 'approvalId', kind: 'uuid', required: true, nullable: false, labels: {}, hints: {}, scale: null, options: null }], scopes: ['approval.decide'] })),
  queries: [],
  records: [],
  events: [],
};

function Where() {
  return <output data-testid="location">{useLocation().pathname}</output>;
}

it('RV55: signs in, comes back to the card, and sends nothing again by itself', async () => {
  const server = new ApprovalCardServer();
  const json = (body: unknown) => new Response(JSON.stringify(body), { status: 200 });
  vi.stubGlobal('fetch', (async (input, init) => {
    const path = String(input);
    if (!server.tokenExpired) {
      if (path === '/contracts') return json(CONTRACTS);
      if (path === '/views') return json([]);
      if (path.startsWith('/companies')) return json([COMPANY]);
      if (path === '/me/commands') return json({ commands: ['approval.approve', 'approval.reject'] });
    }
    return server.fetch(input, init);
  }) as typeof fetch);
  const user: AuthUser = { id: 'p-peeter', name: 'Peeter Pirn', email: 'peeter@example.com', tenant: 'dev', scopes: ['approval.decide'], accessToken: 'one' };
  let signedIn: AuthUser | null = user;
  const service: AuthService = {
    kind: 'dev',
    getUser: async () => signedIn,
    signIn: async () => {
      signedIn = { ...user, accessToken: 'two' };
      server.tokenExpired = false;
    },
    signOut: async () => {
      signedIn = null;
    },
    forget: async () => {
      signedIn = null;
    },
  } as AuthService;

  const { user: person } = renderIn(
    <AuthProvider service={service}>
      <MemoryRouter initialEntries={[cardPath()]}>
        <Routes>
          <Route path="/signin" element={<SignInPage />} />
          <Route path="/approvals/:approvalId" element={<RequireAuth><SessionProvider apiBaseUrl=""><ApprovalPage /></SessionProvider></RequireAuth>} />
        </Routes>
        <Where />
      </MemoryRouter>
    </AuthProvider>,
  );
  const approve = await ready();
  server.tokenExpired = true;
  await person.click(approve);

  await waitFor(() => expect(location()).toBe('/signin'));
  expect(server.commits).toEqual([]);
  await person.click(screen.getAllByRole('button').find((b) => b.textContent?.includes('@'))!);

  await waitFor(() => expect(location()).toBe(cardPath()));
  await ready();
  expect(part(H.asked)).toHaveTextContent('Monthly fee');
  expect(server.approvals()).toEqual([]);
  expect(server.request(R1).status).toBe('pending');
  vi.unstubAllGlobals();
});
