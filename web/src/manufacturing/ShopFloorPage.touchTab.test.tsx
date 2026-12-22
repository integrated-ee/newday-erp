import { act, screen, waitFor } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router';
import type { Company } from '../api/client';
import type { RecordData } from '../contracts/types';
import type { Session } from '../shell/session';
import { approvalServer } from '../test/approvalServer';
import { fakeClient, result } from '../test/fixtures';
import { renderIn } from '../test/render';
import { ShopFloorPage } from './ShopFloorPage';

// #812, third review of #871 (minors 1, 2 and 6): after a hold, a booking's button stays off until an input of its own tab
// is touched, with a hint why; touching another tab's inputs leaves it off, the posting date (every booking's) turns
// every one on. Typing the same value again counts as touching, and so does a touch while the booking was on its way.
// After no answer the page says the result is unknown and that posting again unchanged is safe. From the reviewer's
// probes Probe.tabs.test.tsx and Probe.touch.test.tsx, with their findings turned into assertions.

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
    components: [{ lineNo: 1, itemNo: 'BOARD', description: 'Board', locationCode: 'PLANT', quantityPer: 1, expectedQuantity: 10, consumedQuantity: 2, unit: 'PCS' }],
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
type Client = ReturnType<typeof fakeClient>;

async function post(user: User, client: Client, button: string, executes: number) {
  await user.click(screen.getByRole('button', { name: button }));
  await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(executes), { timeout: 4000 });
  await screen.findByRole('button', { name: button }, { timeout: 4000 });
}

async function twoHoursOnAssembly(user: User) {
  await screen.findByRole('heading', { level: 2, name: /MO-1 — TABLE/ });
  await user.click(screen.getByRole('button', { name: /20 · ASSY/ }));
  await user.click(screen.getByRole('button', { name: '+2 h' }));
}

async function threeBoards(user: User) {
  await user.click(screen.getByRole('tab', { name: 'Consumption' }));
  await user.click(screen.getByRole('button', { name: /BOARD/ }));
  const quantity = screen.getByLabelText('Quantity');
  await user.clear(quantity);
  await user.type(quantity, '3');
}

const WAITING = /Waiting for approval/;
const HINT = 'Enter the next booking to post again.';
const settle = () => act(() => new Promise<void>((r) => setTimeout(r, 40)));
const button = (name: string) => screen.getByRole('button', { name }) as HTMLButtonElement;

describe('#812 the hold of a booking keeps its own button off (third review of #871)', () => {
  it('time held, an input of Consumption touched, back to Time: Post time is still off, with the hint why', async () => {
    const { client, server, user } = setup();
    await twoHoursOnAssembly(user);
    await post(user, client, 'Post time', 1);
    await screen.findByText(WAITING);
    expect(button('Post time')).toBeDisabled();
    expect(button('Post time')).toHaveAccessibleDescription(HINT);

    await threeBoards(user);
    await user.click(screen.getByRole('tab', { name: 'Time' }));

    expect(button('Post time')).toBeDisabled();
    expect(screen.getByText(HINT)).toBeInTheDocument();
    expect(await server.answers()).toEqual(['approval-1']);
  });

  it('consumption held, then Time touched: Post consumption stays off, and Post time is on', async () => {
    const { client, user } = setup();
    await screen.findByRole('heading', { level: 2, name: /MO-1 — TABLE/ });
    await threeBoards(user);
    await post(user, client, 'Post consumption', 1);
    await screen.findByText(WAITING);

    await user.click(screen.getByRole('tab', { name: 'Time' }));
    await user.click(screen.getByRole('button', { name: /20 · ASSY/ }));
    expect(button('Post time')).toBeEnabled();
    await user.click(screen.getByRole('tab', { name: 'Consumption' }));

    expect(button('Post consumption')).toBeDisabled();
    expect(button('Post consumption')).toHaveAccessibleDescription(HINT);
  });

  it('the posting date is every booking’s: touched, every held button is on again', async () => {
    const { client, user } = setup();
    await twoHoursOnAssembly(user);
    await post(user, client, 'Post time', 1);
    await threeBoards(user);
    await post(user, client, 'Post consumption', 2);
    expect(button('Post consumption')).toBeDisabled();

    const date = screen.getByLabelText('Posting date');
    await user.clear(date);
    await user.type(date, '03.11.2026');
    await user.tab();

    expect(button('Post consumption')).toBeEnabled();
    expect(screen.queryByText(HINT)).not.toBeInTheDocument();
    await user.click(screen.getByRole('tab', { name: 'Time' }));
    expect(button('Post time')).toBeEnabled();
  });
});

describe('#812 what counts as touching a held booking (third review of #871, minor 2)', () => {
  it('the same number typed over itself: Post time is on again, and the booking is a new one', async () => {
    const { client, server, user } = setup();
    await twoHoursOnAssembly(user);
    await post(user, client, 'Post time', 1);
    await screen.findByText(WAITING);

    const hours = screen.getByLabelText('Hours');
    await user.tripleClick(hours);
    await user.keyboard('2');

    expect(hours).toHaveValue('2');
    expect(button('Post time')).toBeEnabled();
    expect(screen.queryByText(HINT)).not.toBeInTheDocument();
    await post(user, client, 'Post time', 2);
    const [first, second] = server.executedIds();
    expect(second).not.toBe(first);
    expect(server.approvals.size).toBe(2);
  });

  it('an input changed while the booking is on its way, which is then held: what the screen shows is the next booking', async () => {
    const { client, server, user } = setup();
    await twoHoursOnAssembly(user);
    const inner = client.execute.getMockImplementation()!;
    let letGo = () => {};
    client.execute.mockImplementationOnce(async (...args) => {
      await new Promise<void>((resolve) => {
        letGo = resolve;
      });
      return inner(...args);
    });
    await user.click(screen.getByRole('button', { name: 'Post time' }));
    await user.click(screen.getByRole('button', { name: '+1 h' }));
    await act(async () => letGo());
    await settle();

    expect(await screen.findByText(WAITING)).toBeInTheDocument();
    expect(screen.getByLabelText('Hours')).toHaveValue('1');
    expect(button('Post time')).toBeEnabled();
    await post(user, client, 'Post time', 2);
    expect(server.approvals.size, 'two bookings wait: two hours and one hour').toBe(2);
  });
});

describe('#812 no answer on the shop floor (third review of #871, minor 6)', () => {
  it('says the result is unknown and that posting again unchanged is safe; posted again, it is booked once', async () => {
    const { client, server, user } = setup(false);
    await twoHoursOnAssembly(user);
    server.loseNextAnswer();
    await post(user, client, 'Post time', 1);

    expect(screen.getByText('No answer from the server, so the result is unknown. Posting again is safe if nothing is changed: it is never booked twice.')).toBeInTheDocument();
    expect(screen.queryByText(/Could not reach the server/)).not.toBeInTheDocument();

    await post(user, client, 'Post time', 2);
    expect(await screen.findByText('Already posted as MP-4; nothing new was booked.')).toBeInTheDocument();
    const [first, second] = server.executedIds();
    expect(second).toBe(first);
  });
});
