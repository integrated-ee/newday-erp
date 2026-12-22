import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { Company } from '../api/client';
import type { SystemClient, SystemModules } from '../api/system';
import type { AuthUser } from '../auth/auth';
import type { Session } from '../shell/session';
import { approvalServer } from '../test/approvalServer';
import { fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { systemAnswer } from '../test/systemFixtures';
import { SystemModulesPage } from './SystemModulesPage';

// #812, review of #871: a decision rule's Apply held for approval. Its command id is bound to the payload it went out
// with: applied again unchanged, the server answers the same approval; another provider is another request, and going
// back to the first asks about its approval again (it no longer draws a new id on every edit); after a rejection the
// preview shows it, and the next preview takes a new id. The server is a stand-in with the kernel's answers
// (test/approvalServer.ts).

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('../shell/session', () => ({ useSession: () => session.value }));

const realCatalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));

const DEMO: Company = { id: 'demo', name: 'Demo OÜ', registrationNumber: '12345678', baseCurrency: 'EUR', timeZone: 'Europe/Tallinn' };

const t = (en: string, et: string) => ({ en, et });

function answer(): SystemModules {
  const raw = systemAnswer({ country: 'EE', ee: 11, eu: 1 });
  const company = {
    ...raw.company!,
    rules: [
      {
        slot: 'toy.discount',
        module: 'toy.pricing',
        title: t('Customer discount', 'Kliendi allahindlus'),
        description: t('The discount a quote gives the customer.', 'Allahindlus, mille pakkumine kliendile annab.'),
        provider: 'built-in',
        bindingVersion: null,
        providerMissing: false,
        providers: [
          { name: 'toy.loyalty', module: 'toy.loyalty', title: t('Loyalty discount', 'Püsikliendi allahindlus'), description: t('The loyalty percent.', 'Püsikliendi protsent.') },
          { name: 'toy.flat-five', module: 'toy.flat', title: t('Flat 5 %', 'Kindel 5 %'), description: t('Always 5 percent.', 'Alati 5 protsenti.') },
        ],
      },
    ],
  };
  return { ...raw, company } as unknown as SystemModules;
}

async function given() {
  const client = Object.assign(fakeClient(), { getSystemModules: vi.fn<SystemClient['getSystemModules']>(async () => answer()) });
  const server = approvalServer(client);
  const scopes = ['setup.admin'];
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
  renderIn(
    <MemoryRouter initialEntries={['/setup/system']}>
      <Routes>
        <Route path="/setup/system" element={<SystemModulesPage />} />
      </Routes>
    </MemoryRouter>,
  );
  const rules = await screen.findByRole('table', { name: 'Decision rules' });
  fireEvent.click(within(rules).getByRole('button', { name: 'Change' }));
  const dialog = await screen.findByRole('dialog');
  const select = within(dialog)
    .getAllByRole('combobox')
    .find((c) => within(c).queryAllByRole('option').length > 0)!;
  return { client, server, dialog, select };
}

type Given = Awaited<ReturnType<typeof given>>;

/** Picks the provider, simulates and applies; resolves once the execute has been answered. */
async function applyProvider({ client, dialog, select }: Given, provider: string) {
  if ((select as HTMLSelectElement).value !== provider) fireEvent.change(select, { target: { value: provider } });
  const simulated = client.simulate.mock.calls.length;
  fireEvent.click(within(dialog).getByRole('button', { name: 'Simulate' }));
  await waitFor(() => expect(client.simulate).toHaveBeenCalledTimes(simulated + 1));
  const apply = within(dialog).getByRole('button', { name: 'Apply' });
  await waitFor(() => expect(apply).toBeEnabled());
  const executed = client.execute.mock.calls.length;
  fireEvent.click(apply);
  await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(executed + 1));
  await waitFor(() => expect(within(dialog).getByRole('button', { name: 'Simulate' })).toBeEnabled());
}

describe('#812 a decision rule applied while it waits for approval', () => {
  it('applied again unchanged: the same command id, the same approval', async () => {
    const g = await given();
    await applyProvider(g, 'toy.loyalty');
    expect(await within(g.dialog).findByText(/Waiting for approval/)).toBeInTheDocument();

    await applyProvider(g, 'toy.loyalty');

    expect(await g.server.answers()).toEqual(['approval-1', 'approval-1']);
    expect(g.server.approvals.size).toBe(1);
  });

  it('A held, B applied, A again: A asks about its own approval, not a second one', async () => {
    const g = await given();
    await applyProvider(g, 'toy.loyalty');
    await applyProvider(g, 'toy.flat-five');
    await applyProvider(g, 'toy.loyalty');

    expect(await g.server.answers()).toEqual(['approval-1', 'approval-2', 'approval-1']);
    expect(g.server.approvals.size).toBe(2);
  });

  it('rejected: the preview says so, and the next preview and Apply are a new request', async () => {
    const g = await given();
    await applyProvider(g, 'toy.loyalty');
    g.server.rejectAll();

    fireEvent.click(within(g.dialog).getByRole('button', { name: 'Simulate' }));
    expect(await within(g.dialog).findByText(/approval\.rejected|rejected/i)).toBeInTheDocument();
    expect(within(g.dialog).getByRole('button', { name: 'Apply' })).toBeDisabled();

    await applyProvider(g, 'toy.loyalty');

    expect(await g.server.answers()).toEqual(['approval-1', 'approval-2']);
    const ids = g.server.executedIds();
    expect(ids[1]).not.toBe(ids[0]);
  });
});
