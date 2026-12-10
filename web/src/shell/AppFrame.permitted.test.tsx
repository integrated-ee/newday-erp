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

// docs/specs/ui-permissions.md U68 (#244) in the app frame, on the real contracts: Ctrl+K offers what the session
// permits (the server's list for the company). accountant@dev's token covers Import bank statement through
// payment.post; the server does not list it for her, so the palette must not offer it.

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));
const accountantScopes = [...DEV_USERS.find((u) => u.email === 'accountant@dev')!.scopes];
const label = (name: string) => catalog.commands.find((c) => c.name === name)!.label.en!;

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('./session', () => ({ useSession: () => session.value }));

const views: ViewDefinition[] = [
  { id: 'sales.invoice', version: 1, kind: 'form', title: { en: 'New sales invoice', et: 'Uus müügiarve' }, command: 'sales.post-invoice' },
];
const listed = new Set(['customer.create', 'payment.record-received', 'sales.post-credit-memo', 'sales.post-invoice', 'settlement.apply-payment']);

function renderFrame() {
  auth.user = { id: 'p-2', name: 'Dev Accountant', email: 'accountant@dev', tenant: 'dev', scopes: accountantScopes, accessToken: 'dev:accountant@dev' };
  session.value = {
    client: fakeClient(),
    catalog,
    views,
    companies: [{ id: 'demo', name: 'Demo OÜ', baseCurrency: 'EUR' }],
    company: { id: 'demo', name: 'Demo OÜ', baseCurrency: 'EUR' },
    switchCompany: () => {},
    commandLabel: (name) => catalog.commands.find((c) => c.name === name)?.label.en ?? name,
    userScopes: accountantScopes,
    permitted: (name) => listed.has(name),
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

describe('AppFrame palette offers what the session permits (U68)', () => {
  it('Ctrl+K "bank statement": no Import bank statement, though the token covers it', async () => {
    const { user } = renderFrame();
    await screen.findByText('Page body');

    await user.keyboard('{Control>}k{/Control}');
    const dialog = await screen.findByRole('dialog');
    await user.type(within(dialog).getByRole('combobox'), 'bank statement');

    expect(within(dialog).queryByRole('option', { name: new RegExp(label('bank-statement.import')) })).not.toBeInTheDocument();
  });

  it('Ctrl+K "payment": Record received payment is offered, Create payment file is not', async () => {
    const { user } = renderFrame();
    await screen.findByText('Page body');

    await user.keyboard('{Control>}k{/Control}');
    const dialog = await screen.findByRole('dialog');
    await user.type(within(dialog).getByRole('combobox'), 'payment');

    expect(await within(dialog).findByRole('option', { name: new RegExp(label('payment.record-received')) })).toBeInTheDocument();
    expect(within(dialog).queryByRole('option', { name: new RegExp(label('payment-file.create')) })).not.toBeInTheDocument();
  });
});
