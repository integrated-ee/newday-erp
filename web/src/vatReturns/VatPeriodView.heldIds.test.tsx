import { screen, waitFor, within } from '@testing-library/react';
import type { AuthUser } from '../auth/auth';
import type { EventSummary } from '../contracts/types';
import type { Session } from '../shell/session';
import { approvalServer } from '../test/approvalServer';
import { result } from '../test/fixtures';
import { KMD_NOV_OPEN_JSON, KMD_NOVEMBER_PREVIEW_CONTENT, KMD_NOVEMBER_PREVIEW_HASH } from '../test/vatReturnFixtures';
import { FILER_SCOPES, renderVat, sessionWith, userWith, vatClient } from '../test/vatReturnPages';

// #812, review of #871 (minor 4): a VAT return filing held for approval. Filing the same return again while it waits,
// also after leaving the page and coming back, is the same command (the same id), so the server answers the same
// approval and never files twice; a rejected filing's id is not sent again; another channel is another filing. The
// server is a stand-in with the kernel's answers (test/approvalServer.ts).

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

function given() {
  const client = vatClient(KMD_NOV_OPEN_JSON);
  const server = approvalServer(client, {
    simulated: (_name, payload) => result({ status: 'simulated', commandId: String(payload.commandId), events: FILED_EVENTS }),
    committed: (_name, payload) => result({ status: 'committed', commandId: String(payload.commandId), events: FILED_EVENTS }),
  });
  auth.user = userWith(FILER_SCOPES);
  session.value = sessionWith(client);
  return { client, server };
}

type User = ReturnType<typeof renderVat>['user'];

async function fileReturn(user: User) {
  await screen.findByRole('table', { name: 'Boxes' });
  await user.click(screen.getByRole('button', { name: 'File return' }));
  const dialog = await screen.findByRole('dialog', { name: 'File the VAT return?' });
  await user.click(within(dialog).getByRole('button', { name: 'File' }));
  await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
}

const WAITING = /Waiting for approval/;

describe('#812 a VAT return filing held for approval', () => {
  it('filed again while it waits: the same command id, the same approval', async () => {
    const { server } = given();
    const { user } = renderVat([KMD_NOV]);
    await fileReturn(user);
    expect(await screen.findByText(WAITING)).toBeInTheDocument();

    await fileReturn(user);

    const [a, b] = server.executedIds();
    expect(b).toBe(a);
    expect(await server.answers()).toEqual(['approval-1', 'approval-1']);
  });

  it('after leaving the page and coming back: the same command id, the same approval', async () => {
    const { server } = given();
    const first = renderVat([KMD_NOV]);
    await fileReturn(first.user);
    await screen.findByText(WAITING);
    first.unmount();

    const { user } = renderVat([KMD_NOV]);
    await fileReturn(user);

    const [a, b] = server.executedIds();
    expect(b).toBe(a);
    expect(await server.answers()).toEqual(['approval-1', 'approval-1']);
  });

  it('rejected: the refusal is told, and the next filing is a new command with a new id', async () => {
    const { client, server } = given();
    const { user } = renderVat([KMD_NOV]);
    await fileReturn(user);
    await screen.findByText(WAITING);
    server.rejectAll();

    await user.click(screen.getByRole('button', { name: 'File return' }));
    expect(await screen.findByText(/Refused: approval\.rejected/)).toBeInTheDocument();
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    await fileReturn(user);

    const [a, b] = server.executedIds();
    expect(b).not.toBe(a);
    expect(client.simulate.mock.calls.map(([, p]) => String(p.commandId))).toEqual([a, a, b]);
    expect(await server.answers()).toEqual(['approval-1', 'approval-2']);
  });

  it('another channel is another filing: a new command id', async () => {
    const { server } = given();
    const { user } = renderVat([KMD_NOV]);
    await fileReturn(user);
    await screen.findByText(WAITING);

    await user.selectOptions(screen.getByRole('combobox', { name: 'Channel' }), 'emta');
    await fileReturn(user);

    const [a, b] = server.executedIds();
    expect(b).not.toBe(a);
    expect(await server.answers()).toEqual(['approval-1', 'approval-2']);
  });
});
