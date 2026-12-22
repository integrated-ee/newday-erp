import { act, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router';
import type { Company } from '../api/client';
import type { CommandResult, RecordData } from '../contracts/types';
import type { Session } from '../shell/session';
import { approvalServer } from '../test/approvalServer';
import { fakeClient, result } from '../test/fixtures';
import { renderIn } from '../test/render';
import { ShopFloorPage } from './ShopFloorPage';

// #812, fourth review of #871 (2): another order of the company is picked while a booking is on its way. Its answer is
// told all the same, on the order now shown and naming the order it was for: a hold (*The booking for MO-1 waits for
// approval*, with the queue link), a refusal or no answer (under the heading *The booking for MO-1*). The held booking
// stays waiting, and that order's next booking is a new one. An error of the order now shown keeps the usual heading,
// and a commit is not told there (as before). From the reviewer's probe Probe.otherOrder.test.tsx, with its findings
// turned into assertions.

const session: { value: Session | null } = { value: null };
vi.mock('../shell/session', () => ({ useSession: () => session.value }));

const DEMO: Company = { id: 'demo', name: 'Demo OÜ', baseCurrency: 'EUR', timeZone: 'Europe/Tallinn' };

const ORDER_ROWS = [
  { id: 'MO-1', orderNo: 'MO-1', itemNo: 'TABLE', description: 'Table', locationCode: 'PLANT', status: 'released', startDate: '2026-11-02', dueDate: '2026-11-05', quantity: 10, outputQuantity: 4 },
  { id: 'MO-2', orderNo: 'MO-2', itemNo: 'TABLE', description: 'Second', locationCode: 'PLANT', status: 'released', startDate: '2026-11-02', dueDate: '2026-11-05', quantity: 10, outputQuantity: 4 },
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
const SECOND: RecordData = { ...ORDER, id: 'MO-2', stream: 'manufacturing.production-order/demo:MO-2', values: { ...ORDER.values, no: 'MO-2', description: 'Second' } };

const FINISHED = 'Operation 20 of MO-1 is finished; no more time can be posted on it.';
const posted = (payload: Record<string, unknown>) => result({ status: 'committed', commandId: String(payload.commandId), numbers: [{ series: 'MP', number: 'MP-4', preview: false }] });

function setup({ hold = true, committed = posted }: { hold?: boolean; committed?: (payload: Record<string, unknown>) => CommandResult } = {}) {
  const client = fakeClient();
  client.queryPage.mockImplementation(async (name) => (name === 'production.order-list' ? { rows: ORDER_ROWS, nextAfter: null } : { rows: [], nextAfter: null }));
  client.getRecord.mockImplementation(async (_entity, id) => (id === 'MO-1' ? ORDER : id === 'MO-2' ? SECOND : null));
  const server = approvalServer(client, { hold: () => hold, committed: (_name, payload) => committed(payload) });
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

const settle = () => act(() => new Promise<void>((r) => setTimeout(r, 40)));
const button = (name: string) => screen.getByRole('button', { name }) as HTMLButtonElement;

async function twoHoursOnAssembly(user: User, orderNo = 'MO-1') {
  await screen.findByRole('heading', { level: 2, name: new RegExp(`${orderNo} — TABLE`) }, { timeout: 4000 });
  await user.click(screen.getByRole('button', { name: /20 · ASSY/ }));
  await user.click(screen.getByRole('button', { name: '+2 h' }));
}

/** Picks an order from the list and waits until it is shown. */
async function pick(user: User, orderNo: string) {
  await user.click(screen.getAllByRole('button').find((b) => (b.textContent ?? '').includes(orderNo))!);
  await screen.findByRole('heading', { level: 2, name: new RegExp(`${orderNo} — TABLE`) }, { timeout: 4000 });
  await settle();
}

/** Holds the next execute on its way until the returned function lets it arrive (`fails`: it then never answers). */
function onItsWay(client: Client, fails = false) {
  const inner = client.execute.getMockImplementation()!;
  let arrive = () => {};
  client.execute.mockImplementationOnce(async (...args) => {
    await new Promise<void>((r) => {
      arrive = r;
    });
    if (fails) throw new TypeError('Failed to fetch');
    return inner(...args);
  });
  return async () => {
    await act(async () => arrive());
    await settle();
  };
}

/** The alert under the heading `title` (an error summary's). */
async function alertTitled(title: string) {
  const heading = await screen.findByRole('heading', { level: 2, name: title }, { timeout: 4000 });
  return heading.closest('[role="alert"]') as HTMLElement;
}

describe('#812 the answer to a booking after another order was picked (fourth review of #871)', () => {
  it('held: the order now shown says the booking for MO-1 waits for approval; back on MO-1, the same work is a new booking', async () => {
    const { client, server, user } = setup();
    await twoHoursOnAssembly(user);
    const arrive = onItsWay(client);
    await user.click(button('Post time'));
    await pick(user, 'MO-2');

    await arrive();

    const notice = await screen.findByText('The booking for MO-1 waits for approval: nothing changes until a person approves it.', {}, { timeout: 4000 });
    expect(notice).toHaveAttribute('role', 'status');
    expect(within(notice).getByRole('link', { name: 'Open the queue' })).toBeInTheDocument();
    expect(screen.getByRole('heading', { level: 2, name: /MO-2 — TABLE/ })).toBeInTheDocument();
    expect(screen.queryByText(/^Waiting for approval/)).not.toBeInTheDocument();
    expect(button('Post time')).toBeEnabled();

    await pick(user, 'MO-1');
    await twoHoursOnAssembly(user);
    await user.click(button('Post time'));

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(2), { timeout: 4000 });
    expect(await server.answers()).toEqual(['approval-1', 'approval-2']);
    const [first, second] = server.executedIds();
    expect(second).not.toBe(first);
  });

  it('refused: the order now shown tells the refusal under the heading naming MO-1; its own error keeps the usual heading', async () => {
    const { client, user } = setup({
      hold: false,
      committed: () => result({ status: 'refused', errors: [{ code: 'manufacturing.operation-finished', message: FINISHED, field: 'lines[0].operationNo' }] }),
    });
    await twoHoursOnAssembly(user);
    const arrive = onItsWay(client);
    await user.click(button('Post time'));
    await pick(user, 'MO-2');

    await arrive();

    const refusal = await alertTitled('The booking for MO-1');
    expect(refusal).toHaveTextContent(FINISHED);
    expect(screen.getByRole('heading', { level: 2, name: /MO-2 — TABLE/ })).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: /20 · ASSY/ }));
    await user.clear(screen.getByLabelText('Hours'));
    await user.type(screen.getByLabelText('Hours'), 'abc');
    await user.click(button('Post time'));

    const own = await alertTitled('Please fix the following');
    expect(own).not.toHaveTextContent(FINISHED);
    expect(refusal).toHaveTextContent(FINISHED);
    expect(client.execute).toHaveBeenCalledTimes(1);
  });

  it('no answer: the order now shown says the result is unknown, under the heading naming MO-1', async () => {
    const { client, user } = setup({ hold: false });
    await twoHoursOnAssembly(user);
    const arrive = onItsWay(client, true);
    await user.click(button('Post time'));
    await pick(user, 'MO-2');

    await arrive();

    const unknown = await alertTitled('The booking for MO-1');
    expect(unknown).toHaveTextContent('No answer from the server, so the result is unknown.');
    expect(screen.queryByRole('heading', { level: 2, name: 'Please fix the following' })).not.toBeInTheDocument();
  });

  it('control: a commit on its way is not told on the order now shown (as before)', async () => {
    const { client, user } = setup({ hold: false });
    await twoHoursOnAssembly(user);
    const arrive = onItsWay(client);
    await user.click(button('Post time'));
    await pick(user, 'MO-2');

    await arrive();

    await waitFor(() => expect(button('Post time')).toBeEnabled(), { timeout: 4000 });
    expect(screen.queryByText(/MO-1/, { selector: '[role="status"], [role="alert"] *' })).not.toBeInTheDocument();
    expect(screen.queryByText(/Posted MP-4/)).not.toBeInTheDocument();
  });

  it('control: an answer for the order still shown keeps the usual words', async () => {
    const { user } = setup();
    await twoHoursOnAssembly(user);

    await user.click(button('Post time'));

    expect(await screen.findByText(/^Waiting for approval: nothing changes until a person approves it\./, {}, { timeout: 4000 })).toBeInTheDocument();
    expect(screen.queryByText(/The booking for/)).not.toBeInTheDocument();
  });
});
