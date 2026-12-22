import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { Company } from '../api/client';
import type { SystemClient, SystemModules } from '../api/system';
import type { AuthUser } from '../auth/auth';
import type { Session } from '../shell/session';
import { approvalServer } from '../test/approvalServer';
import { fakeClient, result } from '../test/fixtures';
import { renderIn } from '../test/render';
import { SYSTEM_EE_BEHIND_JSON, SYSTEM_EE_NEEDS_CONFIRMATION_JSON } from '../test/systemFixtures';
import { SystemModulesPage } from './SystemModulesPage';

// #812, review of #871 (minor 2, minor 4): the System modules page's commands held for approval. Mark as read held:
// the page says it waits and links to the queue (it said nothing). Update pack held, then updated again: the same
// command id, so the server answers the same approval; Mark as read pressed again likewise. The server is a stand-in
// with the kernel's answers (test/approvalServer.ts).

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('../shell/session', () => ({ useSession: () => session.value }));

const realCatalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));

const DEMO: Company = { id: 'demo', name: 'Demo OÜ', registrationNumber: '12345678', baseCurrency: 'EUR', timeZone: 'Europe/Tallinn' };

function given(json: string) {
  const base = fakeClient();
  const client = Object.assign(base, { getSystemModules: vi.fn<SystemClient['getSystemModules']>(async () => JSON.parse(json) as SystemModules) });
  const server = approvalServer(client, {
    simulated: (_name, payload) =>
      result({ status: 'simulated', commandId: String(payload.commandId), events: [{ type: 'countrypack.applied', data: { packCode: 'EE', version: 11, country: 'EE' } }] }),
  });
  const scopes = ['setup.admin', 'customer.write'];
  auth.user = { id: 'p-1', name: 'Dev Admin', email: 'admin@dev', tenant: 'dev', scopes, accessToken: 'dev:admin@dev' };
  session.value = {
    client,
    catalog: realCatalog,
    views: [],
    companies: [DEMO],
    company: DEMO,
    switchCompany: () => {},
    commandLabel: (name) => realCatalog.commands.find((c) => c.name === name)?.label.en ?? name,
    userScopes: scopes,
    permitted: () => true,
    operationPermitted: () => true,
  };
  const utils = renderIn(
    <MemoryRouter initialEntries={['/setup/system']}>
      <Routes>
        <Route path="/setup/system" element={<SystemModulesPage />} />
      </Routes>
    </MemoryRouter>,
  );
  return { client, server, ...utils };
}

type User = ReturnType<typeof renderIn>['user'];

const WAITING = /Waiting for approval/;

async function updatePack(user: User, executes: number, server: ReturnType<typeof approvalServer>) {
  await user.click(await screen.findByRole('button', { name: 'Update pack' }));
  const preview = await screen.findByRole('region', { name: 'Update preview' });
  await waitFor(() => expect(within(preview).getByRole('button', { name: 'Apply' })).toBeEnabled());
  await user.click(within(preview).getByRole('button', { name: 'Apply' }));
  await waitFor(() => expect(server.executedIds()).toHaveLength(executes));
}

describe('#812 the System modules page held for approval', () => {
  it('Mark as read held: the page says it waits and links to the queue; pressed again, the same command id', async () => {
    const { server, user } = given(SYSTEM_EE_NEEDS_CONFIRMATION_JSON);
    await screen.findByRole('table', { name: 'Country packs' });

    await user.click(screen.getByRole('button', { name: 'Mark as read' }));
    const notice = (await screen.findByText(WAITING)).closest('[role="status"]') as HTMLElement;
    expect(notice).toHaveAttribute('data-approval-id', 'approval-1');
    expect(within(notice).getByRole('link', { name: 'Open the queue' })).toHaveAttribute('href', '/#queue');

    await user.click(await screen.findByRole('button', { name: 'Mark as read' }));
    await waitFor(() => expect(server.executedIds()).toHaveLength(2));
    const [a, b] = server.executedIds();
    expect(b).toBe(a);
    expect(await server.answers()).toEqual(['approval-1', 'approval-1']);
  });

  it('Update pack held, then updated again: the same command id, the same approval', async () => {
    const { client, server, user } = given(SYSTEM_EE_BEHIND_JSON);
    await updatePack(user, 1, server);
    expect(await screen.findByText(WAITING)).toBeInTheDocument();

    await updatePack(user, 2, server);

    const [a, b] = server.executedIds();
    expect(b).toBe(a);
    expect(client.simulate.mock.calls.map(([, p]) => String(p.commandId))).toEqual([a, a]);
    expect(await server.answers()).toEqual(['approval-1', 'approval-1']);
  });

  it('Update pack rejected: the refusal is told, and the next update is a new command with a new id', async () => {
    const { server, user } = given(SYSTEM_EE_BEHIND_JSON);
    await updatePack(user, 1, server);
    await screen.findByText(WAITING);
    server.rejectAll();

    await user.click(await screen.findByRole('button', { name: 'Update pack' }));
    expect(await screen.findByText(/Refused: approval\.rejected/)).toBeInTheDocument();
    await updatePack(user, 2, server);

    const [a, b] = server.executedIds();
    expect(b).not.toBe(a);
    expect(await server.answers()).toEqual(['approval-1', 'approval-2']);
  });
});
