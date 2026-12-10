import { screen } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router';
import type { AuthUser } from '../auth/auth';
import type { CommandMeta, ContractCatalog, QueryMeta } from '../contracts/types';
import { contractCatalog, customerCreate, fakeClient, salesPostInvoice } from '../test/fixtures';
import { renderIn } from '../test/render';
import type { ViewDefinition } from '../views/viewDefinition';
import { ViewPage } from './pages';
import type { Session } from './session';

// #221 on the page itself: ViewPage asks listCreateAction with the signed-in user's scopes. Without the
// command's scope there is no button; a command whose metadata lists no scopes shows it (the server decides).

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

function given(post: CommandMeta, scopes: string[]) {
  const catalog: ContractCatalog = { ...contractCatalog, commands: [customerCreate, post], queries: [...contractCatalog.queries, invoiceListQuery] };
  auth.user = { id: 'u1', name: 'Dev', email: 'dev@dev', tenant: 'dev', scopes, accessToken: 'dev:dev@dev' };
  session.value = {
    client: fakeClient(),
    catalog,
    views,
    companies: [],
    company: { id: 'c1', name: 'Demo OÜ', baseCurrency: 'EUR' },
    switchCompany: () => {},
    commandLabel: (name) => name,
  };
  return renderIn(
    <MemoryRouter initialEntries={['/views/sales.invoice-list']}>
      <Routes>
        <Route path="/views/:id" element={<ViewPage />} />
      </Routes>
    </MemoryRouter>,
  );
}

describe('ViewPage: the list create button follows the user scopes (#221)', () => {
  it('shows New sales invoice, linking the designed form, with the sales.post scope', async () => {
    given({ ...salesPostInvoice, scopes: ['sales.post'] }, ['sales.post']);
    expect(await screen.findByRole('link', { name: 'New sales invoice' })).toHaveAttribute('href', '/views/sales.invoice');
  });

  it('shows no button without the sales.post scope', async () => {
    given({ ...salesPostInvoice, scopes: ['sales.post'] }, ['customer.write']);
    expect(await screen.findByRole('heading', { level: 1, name: 'Sales invoices' })).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'New sales invoice' })).not.toBeInTheDocument();
  });

  it('shows the button when the metadata lists no scopes for the command', async () => {
    const { scopes: _none, ...unscoped } = { ...salesPostInvoice, scopes: undefined };
    given(unscoped, []);
    expect(await screen.findByRole('link', { name: 'New sales invoice' })).toBeInTheDocument();
  });
});
