import { screen, waitFor } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router';
import type { Company } from '../api/client';
import type { RecordData } from '../contracts/types';
import type { Session } from '../shell/session';
import { approvalServer } from '../test/approvalServer';
import { fakeClient, result } from '../test/fixtures';
import { renderIn } from '../test/render';
import { ShopFloorPage } from './ShopFloorPage';

// #812, review of #871 (major 4): a shop floor booking held for approval. Posting the same booking again after no answer
// is the same command, with the same id, so the server answers the same approval; after a commit the next identical
// booking is a new one, with a new id; a changed booking is a new command. From the reviewer's probe
// (Probe.shop.test.tsx) with its assertions turned to the wanted behaviour. The second review of #871 (major 2) changed
// what follows a hold: Post stays off until an input is touched, and the booking after that is a new one
// (ShopFloorPage.heldTouched.test.tsx); the first and last case here say so now.

const session: { value: Session | null } = { value: null };
vi.mock('../shell/session', () => ({ useSession: () => session.value }));

const DEMO: Company = { id: 'demo', name: 'Demo OÜ', baseCurrency: 'EUR', timeZone: 'Europe/Tallinn' };

const ORDER_ROWS = [
  { id: 'MO-1', orderNo: 'MO-1', itemNo: 'TABLE', description: 'Table', locationCode: 'PLANT', status: 'released', startDate: '2026-11-02', dueDate: '2026-11-05', quantity: 10, outputQuantity: 4 },
];

const ORDER: RecordData = {
  id: 'MO-1',
  entity: 'production-order',
  stream: 'manufacturing.production-order/demo:MO-1',
  version: 3,
  values: {
    no: 'MO-1',
    status: 'released',
    itemNo: 'TABLE',
    description: 'Table',
    locationCode: 'PLANT',
    quantity: 10,
    outputQuantity: 4,
    startDate: '2026-11-02',
    dueDate: '2026-11-05',
    components: [],
    operations: [
      { operationNo: 10, workCenterCode: 'CNC', expectedHours: 3, actualHours: 1, crewSize: 1, subcontractPrice: null },
      { operationNo: 20, workCenterCode: 'ASSY', expectedHours: 5, actualHours: 0, crewSize: 1, subcontractPrice: null },
    ],
    outputs: [],
    warnings: [],
    canChange: 'true',
  },
};

function setup(hold = true) {
  const client = fakeClient();
  client.queryPage.mockImplementation(async (name) => (name === 'production.order-list' ? { rows: ORDER_ROWS, nextAfter: null } : { rows: [], nextAfter: null }));
  client.getRecord.mockImplementation(async (_entity, id) => (id === 'MO-1' ? ORDER : null));
  const server = approvalServer(client, {
    hold: () => hold,
    committed: (_name, payload) => result({ status: 'committed', commandId: String(payload.commandId), numbers: [{ series: 'MP', number: 'MP-4', preview: false }] }),
  });
  session.value = {
    client,
    catalog: { version: '1', commands: [], queries: [] },
    views: [],
    companies: [DEMO],
    company: DEMO,
    switchCompany: () => {},
    commandLabel: (name) => name,
    permitted: () => true,
    operationPermitted: () => true,
  };
  const utils = renderIn(
    <MemoryRouter initialEntries={['/manufacturing/shop-floor']}>
      <Routes>
        <Route path="/manufacturing/shop-floor" element={<ShopFloorPage />} />
      </Routes>
    </MemoryRouter>,
  );
  return { client, server, ...utils };
}

type User = ReturnType<typeof renderIn>['user'];

/** Posts and waits until the answer is in (the button says "Post time" again; after a hold it stays off). */
async function postTime(user: User, client: ReturnType<typeof fakeClient>, executes: number) {
  await user.click(screen.getByRole('button', { name: 'Post time' }));
  await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(executes));
  await screen.findByRole('button', { name: 'Post time' });
}

async function twoHoursOnAssembly(user: User) {
  await screen.findByRole('heading', { level: 2, name: /MO-1 — TABLE/ });
  await user.click(screen.getByRole('button', { name: /20 · ASSY/ }));
  await user.click(screen.getByRole('button', { name: '+2 h' }));
}

const WAITING = /Waiting for approval/;

describe('#812 a shop floor booking held for approval', () => {
  it('held: Post stays off while it waits, until an input is touched (review 2 of #871)', async () => {
    const { client, server, user } = setup();
    await twoHoursOnAssembly(user);
    await postTime(user, client, 1);
    expect(await screen.findByText(WAITING)).toBeInTheDocument();

    expect(screen.getByRole('button', { name: 'Post time' })).toBeDisabled();
    expect(await server.answers()).toEqual(['approval-1']);
    expect(server.approvals.size).toBe(1);
  });

  it('after a commit, the next identical booking is a new one, with a new id', async () => {
    const { client, server, user } = setup(false);
    await twoHoursOnAssembly(user);
    await postTime(user, client, 1);
    expect(await screen.findByText('Posted MP-4.')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: /20 · ASSY/ }));
    await user.click(screen.getByRole('button', { name: '+2 h' }));

    await postTime(user, client, 2);

    expect(server.executedBodies()[1]).toBe(server.executedBodies()[0]);
    const [a, b] = server.executedIds();
    expect(b).not.toBe(a);
    expect(await server.answers()).toEqual(['committed', 'committed']);
  });

  it('a changed booking after the hold is a new command, with a new id', async () => {
    const { client, server, user } = setup();
    await twoHoursOnAssembly(user);
    await postTime(user, client, 1);
    await screen.findByText(WAITING);

    await user.click(screen.getByRole('button', { name: /10 · CNC/ }));
    await postTime(user, client, 2);

    const [a, b] = server.executedIds();
    expect(b).not.toBe(a);
    expect(await server.answers()).toEqual(['approval-1', 'approval-2']);
  });

  it('no answer, then posted again: the same id', async () => {
    const { client, server, user } = setup();
    await twoHoursOnAssembly(user);
    server.failNextExecute();
    await postTime(user, client, 1);
    expect(await screen.findByRole('alert')).toBeInTheDocument();

    await postTime(user, client, 2);

    const [a, b] = server.executedIds();
    expect(b).toBe(a);
    expect(await server.answers()).toEqual(['no answer', 'approval-1']);
  });

  it('rejected, then the same work entered again: a new command, never the rejected id (review 2 of #871)', async () => {
    const { client, server, user } = setup();
    await twoHoursOnAssembly(user);
    await postTime(user, client, 1);
    await screen.findByText(WAITING);
    server.rejectAll();

    await user.click(screen.getByRole('button', { name: '+2 h' }));
    await postTime(user, client, 2);

    const [a, b] = server.executedIds();
    expect(b).not.toBe(a);
    expect(await server.answers()).toEqual(['approval-1', 'approval-2']);
  });
});
