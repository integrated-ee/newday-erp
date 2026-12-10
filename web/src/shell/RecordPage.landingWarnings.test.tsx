import { fireEvent, screen } from '@testing-library/react';
import { MemoryRouter, Route, Routes, useNavigate } from 'react-router';
import type { AuthUser } from '../auth/auth';
import type { ContractCatalog } from '../contracts/types';
import { contractCatalog, fakeClient } from '../test/fixtures';
import { allRecords, commandLabel, invoiceRecord, recordCommands, recordQueries } from '../test/recordFixtures';
import { renderIn } from '../test/render';
import { RecordPage } from './pages';
import type { Session } from './session';

// docs/specs/command-warnings.md CW76 and the review of #521 (m4): the warnings a commit lands with belong to the record
// it landed on; moving to another record in the same page (RecordPage stays mounted) does not show them there.

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('./session', () => ({ useSession: () => session.value }));

const warning = { code: 'customer.duplicate-vat-number', message: 'Another customer (cust-1) already has this VAT number.', field: null, rule: 'unique-vat-number', suggestion: null, args: { number: 'cust-1', customerId: 'cust-1' } };

function GoTo() {
  const navigate = useNavigate();
  return (
    <button type="button" onClick={() => void navigate('/records/sales-invoice/SI-2')}>
      next record
    </button>
  );
}

function given() {
  const client = fakeClient();
  client.getRecord.mockImplementation(async () => invoiceRecord);
  client.queryPage.mockImplementation(async () => ({ rows: [], nextAfter: null }));
  const catalog: ContractCatalog = { ...contractCatalog, commands: recordCommands, queries: recordQueries, records: allRecords };
  auth.user = { id: 'u1', name: 'Dev', email: 'dev@dev', tenant: 'dev', scopes: [], accessToken: 'dev:dev@dev' };
  session.value = { client, catalog, views: [], companies: [], company: { id: 'c1', name: 'Demo OÜ', baseCurrency: 'EUR' }, switchCompany: () => {}, commandLabel };
  return renderIn(
    <MemoryRouter initialEntries={[{ pathname: '/records/sales-invoice/SI-1', state: { notice: { en: 'Saved', et: 'Salvestatud' }, warnings: [warning], fieldLabels: {} } }]}>
      <Routes>
        <Route path="/records/:entity/:id" element={<RecordPage />} />
      </Routes>
      <GoTo />
    </MemoryRouter>,
  );
}

afterEach(() => vi.restoreAllMocks());

it('shows the landing warnings on the record they landed on and not on the next record', async () => {
  given();
  expect(await screen.findByText(/Another customer \(cust-1\) already has this VAT number\./)).toBeInTheDocument();

  fireEvent.click(screen.getByRole('button', { name: 'next record' }));

  await screen.findAllByText(/SI-1|SI-2/);
  expect(screen.queryByText(/Another customer \(cust-1\) already has this VAT number\./)).not.toBeInTheDocument();
});
