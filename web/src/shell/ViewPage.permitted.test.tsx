import { screen } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router';
import type { AuthUser } from '../auth/auth';
import type { ContractCatalog, QueryMeta } from '../contracts/types';
import { contractCatalog, customerCreate, fakeClient, salesPostInvoice } from '../test/fixtures';
import { renderIn } from '../test/render';
import type { ViewDefinition } from '../views/viewDefinition';
import { ViewPage } from './pages';
import type { Session } from './session';

// docs/specs/ui-permissions.md U69 (#244) on the page: the list's New button asks the session's `permitted` (the
// server's list for the company), as the palette does, not the token's scopes. The person holds sales.post, but in
// this company the server does not list sales.post-invoice for them (e.g. their role is for another company).

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('./session', () => ({ useSession: () => session.value }));

const invoiceListQuery: QueryMeta = {
  name: 'sales.invoice-list',
  label: { en: 'Sales invoices', et: 'Müügiarved' },
  entity: 'sales-invoice',
  columns: [{ name: 'number', type: 'text', required: true, label: { en: 'No.', et: 'Nr' } }],
};
const views: ViewDefinition[] = [
  { id: 'sales.invoice', version: 1, kind: 'form', title: { en: 'New sales invoice', et: 'Uus müügiarve' }, command: 'sales.post-invoice' },
  { id: 'sales.invoice-list', version: 1, kind: 'grid', title: { en: 'Sales invoices', et: 'Müügiarved' }, query: 'sales.invoice-list', create: { view: 'sales.invoice' } },
];

function given(permitted: (name: string) => boolean) {
  const catalog: ContractCatalog = {
    ...contractCatalog,
    commands: [{ ...customerCreate, scopes: ['customer.write'] }, { ...salesPostInvoice, scopes: ['sales.post'] }],
    queries: [...contractCatalog.queries, invoiceListQuery],
  };
  auth.user = { id: 'u1', name: 'Dev', email: 'dev@dev', tenant: 'dev', scopes: ['sales.post', 'customer.write'], accessToken: 'dev:dev@dev' };
  session.value = {
    client: fakeClient(),
    catalog,
    views,
    companies: [],
    company: { id: 'c1', name: 'Demo OÜ', baseCurrency: 'EUR' },
    switchCompany: () => {},
    commandLabel: (name) => name,
    userScopes: ['sales.post', 'customer.write'],
    permitted,
  };
  return renderIn(
    <MemoryRouter initialEntries={['/views/sales.invoice-list']}>
      <Routes>
        <Route path="/views/:id" element={<ViewPage />} />
      </Routes>
    </MemoryRouter>,
  );
}

describe('ViewPage: the New button follows the session permitted (U69)', () => {
  it('no New sales invoice when the session does not permit it, though the scopes cover it', async () => {
    given((name) => name !== 'sales.post-invoice');
    expect(await screen.findByRole('heading', { level: 1, name: 'Sales invoices' })).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'New sales invoice' })).not.toBeInTheDocument();
  });

  it('New sales invoice when the session permits it', async () => {
    given((name) => name === 'sales.post-invoice');
    expect(await screen.findByRole('link', { name: 'New sales invoice' })).toHaveAttribute('href', '/views/sales.invoice');
  });
});
