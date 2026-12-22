import { screen, waitFor, within } from '@testing-library/react';
import { parseJsonExact } from '../api/adapt';
import { adaptTaxPeriodDetail } from '../api/vatReturns';
import type { AuthUser } from '../auth/auth';
import type { EventSummary } from '../contracts/types';
import type { Session } from '../shell/session';
import { approvalServer } from '../test/approvalServer';
import { result } from '../test/fixtures';
import { KMD_NOV_OPEN_JSON, KMD_NOV_REJECTED_JSON, KMD_NOVEMBER_PREVIEW_CONTENT, KMD_NOVEMBER_PREVIEW_HASH } from '../test/vatReturnFixtures';
import { FILER_SCOPES, renderVat, sessionWith, userWith, vatClient } from '../test/vatReturnPages';

// #812, second review of #871 (minor 6): a VAT return filed, held for approval, approved (filing 1 is recorded), and
// rejected by the authority: the period is open again with the same file. Filing it again is a new filing, with a new
// id: the filings recorded so far are part of what the id is bound to, so the approved filing's id is never sent for it
// (which the server would answer as the first filing, recording nothing new). From the reviewer's probe
// Probe.vat.test.tsx, with its finding turned into an assertion.

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('../shell/session', () => ({ useSession: () => session.value }));

const KMD_NOV = '/vat-returns/KMD/2026-11-01';

const FILED_EVENTS: EventSummary[] = [
  {
    type: 'vat.return-filed',
    data: {
      returnCode: 'KMD',
      periodStart: '2026-11-01',
      filingNo: 1,
      channel: 'manual',
      status: 'filed-by-hand',
      file: { fileName: 'KMD-12345678-2026-11.xml', mediaType: 'application/xml', content: KMD_NOVEMBER_PREVIEW_CONTENT, hash: KMD_NOVEMBER_PREVIEW_HASH },
    },
  } as unknown as EventSummary,
];

type User = ReturnType<typeof renderVat>['user'];

async function fileReturn(user: User) {
  await screen.findByRole('table', { name: 'Boxes' });
  await user.click(screen.getByRole('button', { name: 'File return' }));
  const dialog = await screen.findByRole('dialog', { name: 'File the VAT return?' });
  await user.click(within(dialog).getByRole('button', { name: 'File' }));
  await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
}

it('#812 held, approved, rejected by the authority, filed again unchanged: a new filing with a new id', async () => {
  const client = vatClient(KMD_NOV_OPEN_JSON);
  let period = KMD_NOV_OPEN_JSON;
  client.getTaxPeriod.mockImplementation(async () => adaptTaxPeriodDetail(parseJsonExact(period)));
  const server = approvalServer(client, {
    simulated: (_name, payload) => result({ status: 'simulated', commandId: String(payload.commandId), events: FILED_EVENTS }),
    committed: (_name, payload) => result({ status: 'committed', commandId: String(payload.commandId), events: FILED_EVENTS }),
  });
  auth.user = userWith(FILER_SCOPES);
  session.value = sessionWith(client);

  const first = renderVat([KMD_NOV]);
  await fileReturn(first.user);
  await screen.findByText(/Waiting for approval/);
  server.approveAll();
  // Filing 1 is recorded; the authority rejects it and the period is open again with the same file.
  period = KMD_NOV_REJECTED_JSON;
  first.unmount();

  const { user } = renderVat([KMD_NOV]);
  await screen.findByRole('table', { name: 'Filings' });
  await fileReturn(user);

  const [a, b] = server.executedIds();
  expect(b, 'the second filing is a new command').not.toBe(a);
  expect(await server.answers()).toEqual(['approval-1', 'approval-2']);
});
