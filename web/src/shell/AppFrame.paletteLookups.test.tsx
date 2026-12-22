import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { AuthUser } from '../auth/auth';
import { DEV_USERS } from '../auth/devUsers';
import { fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import type { ViewDefinition } from '../views/viewDefinition';
import { AppFrame } from './AppFrame';
import type { Session } from './session';

// #799 in the app frame, on the real contracts: Ctrl+K takes the catalogue's `lookups` into account, so a command
// whose id nobody can pick there (a required, visible reference without a lookup, no form view) is not offered, even to
// a person who may run everything. Its action stays on its record.

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));
const adminScopes = [...DEV_USERS.find((u) => u.email === 'admin@dev')!.scopes];
const label = (name: string) => catalog.commands.find((c) => c.name === name)!.label.en!;

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('./session', () => ({ useSession: () => session.value }));

const views: ViewDefinition[] = [
  { id: 'sales.invoice', version: 1, kind: 'form', title: { en: 'New sales invoice', et: 'Uus müügiarve' }, command: 'sales.post-invoice' },
  { id: 'bank-entry.propose', version: 1, kind: 'form', title: { en: 'Propose match', et: 'Tee sobitamise ettepanek' }, command: 'bank-entry.propose' },
];

function renderFrame() {
  auth.user = { id: 'p-1', name: 'Dev Admin', email: 'admin@dev', tenant: 'dev', scopes: adminScopes, accessToken: 'dev:admin@dev' };
  session.value = {
    client: fakeClient(),
    catalog,
    views,
    companies: [{ id: 'demo', name: 'Demo OÜ', baseCurrency: 'EUR' }],
    company: { id: 'demo', name: 'Demo OÜ', baseCurrency: 'EUR' },
    switchCompany: () => {},
    commandLabel: (name) => catalog.commands.find((c) => c.name === name)?.label.en ?? name,
    userScopes: adminScopes,
    permitted: () => true,
  };
  return renderIn(
    <MemoryRouter initialEntries={['/']}>
      <Routes>
        <Route element={<AppFrame />}>
          <Route path="/" element={<p>Page body</p>} />
        </Route>
      </Routes>
    </MemoryRouter>,
  );
}

async function search(text: string) {
  const { user } = renderFrame();
  await screen.findByText('Page body');
  await user.keyboard('{Control>}k{/Control}');
  const dialog = await screen.findByRole('dialog');
  await user.type(within(dialog).getByRole('combobox'), text);
  return dialog;
}

describe('#799 AppFrame palette and lookups', () => {
  it.each([
    ['bank-import.reject', 'reject bank statement'],
    ['bank-import.confirm', 'confirm bank statement'],
    ['project-entry.reverse', 'reverse entry'],
    ['e-invoice.discard-inbound', 'discard inbound'],
  ])('Ctrl+K does not offer %s, whose id cannot be picked there', async (name, typed) => {
    const dialog = await search(typed);

    expect(within(dialog).queryAllByRole('option', { name: new RegExp(label(name), 'i') })).toEqual([]);
  });

  it('control: Ctrl+K "credit memo" still offers Post credit memo (its invoice has a lookup)', async () => {
    const dialog = await search('credit memo');

    expect((await within(dialog).findAllByRole('option', { name: new RegExp(label('sales.post-credit-memo')) })).length).toBeGreaterThan(0);
  });

  it('control: Ctrl+K "propose match" still offers the bank entry form view', async () => {
    const dialog = await search('propose match');

    expect((await within(dialog).findAllByRole('option', { name: /Propose match/ })).length).toBeGreaterThan(0);
  });
});
