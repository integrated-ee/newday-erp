import { screen, waitFor } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router';
import type { Company } from '../api/client';
import type { RecordData } from '../contracts/types';
import type { Session } from '../shell/session';
import { approvalServer } from '../test/approvalServer';
import { fakeClient, result } from '../test/fixtures';
import { renderIn } from '../test/render';
import { ShopFloorPage } from './ShopFloorPage';

// #812, second review of #871 (major 2): on the shop floor the same work is often booked again (the next two hours on
// the same operation). After a hold, Post stays off until an input is touched; that starts a new booking with a new id,
// so a genuine second booking of the same content is never swallowed by the first one's approval. A retry after no
// answer is still the same booking, and when the server answers it from what it keeps, the page says nothing new was
// booked. From the reviewer's probe Probe.shop2.test.tsx, with its findings turned into assertions.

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

/** Posts and waits until the answer is in (the button says "Post time" again). */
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
const postButton = () => screen.getByRole('button', { name: 'Post time' });

describe('#812 the same work booked again on the shop floor (second review of #871, major 2)', () => {
  it('after the first booking was approved, the next two hours on the same operation are a new booking', async () => {
    const { client, server, user } = setup();
    await twoHoursOnAssembly(user);
    await postTime(user, client, 1);
    await screen.findByText(WAITING);
    server.approveAll();

    // Later the same day: the next two hours on the same operation, entered anew.
    await user.click(screen.getByRole('button', { name: /10 · CNC/ }));
    await user.click(screen.getByRole('button', { name: /20 · ASSY/ }));
    await user.click(screen.getByRole('button', { name: '+2 h' }));
    await postTime(user, client, 2);

    const [a, b] = server.executedIds();
    expect(server.executedBodies()[1]).toBe(server.executedBodies()[0]);
    expect(b, 'a new booking has a new id').not.toBe(a);
    expect(await server.answers()).toEqual(['approval-1', 'approval-2']);
    expect(screen.queryByText(/MP-4/), 'the first booking is not told as this one').not.toBeInTheDocument();
  });

  it('while the first still waits, the same work entered again is a second booking, with its own approval', async () => {
    const { client, server, user } = setup();
    await twoHoursOnAssembly(user);
    await postTime(user, client, 1);
    await screen.findByText(WAITING);

    await user.click(screen.getByRole('button', { name: '+2 h' }));
    await postTime(user, client, 2);

    const [a, b] = server.executedIds();
    expect(b).not.toBe(a);
    expect(await server.answers()).toEqual(['approval-1', 'approval-2']);
    expect(server.approvals.size).toBe(2);
  });

  it.each([
    ['typing in Hours', async (user: User) => user.type(screen.getByLabelText('Hours'), '5')],
    ['picking an operation', async (user: User) => user.click(screen.getByRole('button', { name: /10 · CNC/ }))],
    ['a quick hours button', async (user: User) => user.click(screen.getByRole('button', { name: '+1 h' }))],
  ])('after a hold Post is off until an input is touched: %s', async (_what, touch) => {
    const { client, user } = setup();
    await twoHoursOnAssembly(user);
    await postTime(user, client, 1);
    await screen.findByText(WAITING);
    expect(postButton()).toBeDisabled();

    await touch(user);

    expect(postButton()).toBeEnabled();
  });

  it('after no answer the button stays on: the retry is the same booking, and a commit kept by the server is told as nothing new', async () => {
    const { client, server, user } = setup(false);
    await twoHoursOnAssembly(user);
    server.loseNextAnswer();
    await postTime(user, client, 1);
    expect(await screen.findByRole('alert')).toBeInTheDocument();
    expect(postButton()).toBeEnabled();

    await postTime(user, client, 2);

    const [a, b] = server.executedIds();
    expect(b).toBe(a);
    expect(await screen.findByText('Already posted as MP-4; nothing new was booked.')).toBeInTheDocument();
  });

  it('a commit answered as it happens says Posted', async () => {
    const { client, user } = setup(false);
    await twoHoursOnAssembly(user);

    await postTime(user, client, 1);

    expect(await screen.findByText('Posted MP-4.')).toBeInTheDocument();
  });
});
