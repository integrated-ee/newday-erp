import { screen, waitFor } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router';
import type { Company } from '../api/client';
import type { Locale, RecordData } from '../contracts/types';
import type { Session } from '../shell/session';
import { fakeClient, refused, result } from '../test/fixtures';
import { renderIn } from '../test/render';
import { ShopFloorPage } from './ShopFloorPage';

const session: { value: Session | null } = { value: null };
vi.mock('../shell/session', () => ({ useSession: () => session.value }));

const DEMO: Company = { id: 'demo', name: 'Demo OÜ', baseCurrency: 'EUR', timeZone: 'Europe/Tallinn' };

const ORDER_ROWS = [
  {
    id: 'MO-1',
    orderNo: 'MO-1',
    itemNo: 'TABLE',
    description: 'Table',
    locationCode: 'PLANT',
    status: 'released',
    startDate: '2026-11-02',
    dueDate: '2026-11-05',
    quantity: 10,
    outputQuantity: 4,
  },
  {
    id: 'MO-10',
    orderNo: 'MO-10',
    itemNo: 'MACHINE',
    description: 'Machine',
    locationCode: 'PLANT',
    status: 'released',
    startDate: '2026-11-03',
    dueDate: '2026-11-10',
    quantity: 5,
    outputQuantity: 0,
  },
];

const ORDER_RECORDS: Record<string, RecordData> = {
  'MO-1': {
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
      components: [
        {
          lineNo: 1,
          itemNo: 'BOARD',
          locationCode: 'PLANT',
          expectedQuantity: 40,
          consumedQuantity: 16,
          openQuantity: 24,
          reserved: 24,
          shortage: 0,
          unplanned: false,
        },
      ],
      operations: [
        { operationNo: 10, workCenterCode: 'CNC', expectedHours: 3, actualHours: 1, crewSize: 1, subcontractPrice: null },
        { operationNo: 20, workCenterCode: 'ASSY', expectedHours: 5, actualHours: 0, crewSize: 1, subcontractPrice: null },
      ],
      outputs: [{ lineNo: 1, itemNo: 'TABLE', role: 'main', plannedQuantity: 10, outputQuantity: 4 }],
      warnings: [{ code: 'reservation.short', message: 'Line 1 is short of 4 BOARD.' }],
      canChange: 'true',
    },
  },
  'MO-10': {
    id: 'MO-10',
    entity: 'production-order',
    stream: 'manufacturing.production-order/demo:MO-10',
    version: 1,
    values: {
      no: 'MO-10',
      status: 'released',
      itemNo: 'MACHINE',
      description: 'Machine',
      locationCode: 'PLANT',
      quantity: 5,
      outputQuantity: 0,
      startDate: '2026-11-03',
      dueDate: '2026-11-10',
      components: [
        {
          lineNo: 1,
          itemNo: 'CONTROLLER',
          locationCode: 'PLANT',
          expectedQuantity: 5,
          consumedQuantity: 0,
          openQuantity: 5,
          reserved: 5,
          shortage: 0,
          unplanned: false,
        },
      ],
      operations: [{ operationNo: 10, workCenterCode: 'FIT', expectedHours: 70, actualHours: 0, crewSize: 1, subcontractPrice: null }],
      outputs: [{ lineNo: 1, itemNo: 'MACHINE', role: 'main', plannedQuantity: 5, outputQuantity: 0 }],
      warnings: [],
      canChange: 'true',
    },
  },
};

function setup(options: { permitted?: readonly string[]; initialPath?: string; locale?: Locale } = {}) {
  const client = fakeClient();
  client.queryPage.mockImplementation(async (name) => (name === 'production.order-list' ? { rows: ORDER_ROWS, nextAfter: null } : { rows: [], nextAfter: null }));
  client.getRecord.mockImplementation(async (_entity, id) => ORDER_RECORDS[id] ?? null);
  client.execute.mockResolvedValue(result({ status: 'committed', numbers: [{ series: 'MP', number: 'MP-4', preview: false }] }));

  const allowed = options.permitted ?? ['production.post-time', 'production.post-consumption', 'production.post-output'];
  session.value = {
    client,
    catalog: { version: '1', commands: [], queries: [] },
    views: [],
    companies: [DEMO],
    company: DEMO,
    switchCompany: () => {},
    commandLabel: (name) => name,
    permitted: (name) => allowed.includes(name),
    operationPermitted: () => true,
  };

  const utils = renderIn(
    <MemoryRouter initialEntries={[options.initialPath ?? '/manufacturing/shop-floor']}>
      <Routes>
        <Route path="/manufacturing/shop-floor" element={<ShopFloorPage />} />
      </Routes>
    </MemoryRouter>,
    options.locale ?? 'en',
  );
  return { client, ...utils };
}

describe('ShopFloorPage (spec shop-floor-planning-board SF2-SF10)', () => {
  it('SF2 & SF8: lists released orders, loads the first order automatically, and renders shortage warnings', async () => {
    setup();
    expect(await screen.findByRole('heading', { level: 2, name: /MO-1 — TABLE/ })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /MO-10/ })).toBeInTheDocument();
    expect(await screen.findByText('Line 1 is short of 4 BOARD.')).toBeInTheDocument();
  });

  it('SF3: scanning/searching an order number and pressing Enter switches to that order', async () => {
    const { user } = setup();
    await screen.findByRole('heading', { level: 2, name: /MO-1 — TABLE/ });

    const search = screen.getByRole('searchbox', { name: 'Scan or search order' });
    await user.type(search, 'MO-10{Enter}');

    expect(await screen.findByRole('heading', { level: 2, name: /MO-10 — MACHINE/ })).toBeInTheDocument();
  });

  it('SF4: posts time on the selected operation with quick hour button and shows posted document number', async () => {
    const { user, client } = setup();
    await screen.findByRole('heading', { level: 2, name: /MO-1 — TABLE/ });

    await user.click(screen.getByRole('button', { name: /20 · ASSY/ }));
    await user.click(screen.getByRole('button', { name: '+2 h' }));
    await user.click(screen.getByRole('button', { name: 'Post time' }));

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    expect(client.execute.mock.calls[0]?.[0]).toBe('production.post-time');
    expect(client.execute.mock.calls[0]?.[1]).toMatchObject({
      orderNo: 'MO-1',
      lines: [{ operationNo: 20, hours: '2' }],
    });
    expect(await screen.findByText('Posted MP-4.')).toBeInTheDocument();
  });

  it('SF5: posts consumption with open quantity prefill and optional lot/serials', async () => {
    const { user, client } = setup();
    await screen.findByRole('heading', { level: 2, name: /MO-1 — TABLE/ });

    await user.click(screen.getByRole('tab', { name: 'Consumption' }));
    const qty = screen.getByRole('textbox', { name: 'Quantity' });
    expect(qty).toHaveValue('24');
    await user.clear(qty);
    await user.type(qty, '10');
    await user.type(screen.getByRole('textbox', { name: 'Lot' }), 'LOT-A');
    await user.click(screen.getByRole('button', { name: 'Post consumption' }));

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    expect(client.execute.mock.calls[0]?.[0]).toBe('production.post-consumption');
    expect(client.execute.mock.calls[0]?.[1]).toMatchObject({
      orderNo: 'MO-1',
      lines: [{ componentLineNo: 1, quantity: '10', lot: 'LOT-A' }],
    });
  });

  it('SF6: posts output with remaining quantity prefill and lot', async () => {
    const { user, client } = setup();
    await screen.findByRole('heading', { level: 2, name: /MO-1 — TABLE/ });

    await user.click(screen.getByRole('tab', { name: 'Output' }));
    const qty = screen.getByRole('textbox', { name: 'Quantity' });
    expect(qty).toHaveValue('6');
    await user.type(screen.getByRole('textbox', { name: 'Lot' }), 'T-9');
    await user.click(screen.getByRole('button', { name: 'Post output' }));

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    expect(client.execute.mock.calls[0]?.[0]).toBe('production.post-output');
    expect(client.execute.mock.calls[0]?.[1]).toMatchObject({
      orderNo: 'MO-1',
      lines: [{ outputLineNo: 1, quantity: '6', lot: 'T-9' }],
    });
  });

  it('SF7: displays server refusals via ErrorDisplay without a confirmation notice', async () => {
    const { user, client } = setup();
    client.execute.mockResolvedValueOnce(refused({ code: 'stock.insufficient', message: 'Not enough stock.' }));
    await screen.findByRole('heading', { level: 2, name: /MO-1 — TABLE/ });

    await user.click(screen.getByRole('button', { name: 'Post time' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('Not enough stock.');
    expect(screen.queryByText(/Posted MP-/)).not.toBeInTheDocument();
  });

  it('SF7b: rejects invalid non-numeric input locally before calling execute', async () => {
    const { user, client } = setup();
    await screen.findByRole('heading', { level: 2, name: /MO-1 — TABLE/ });

    const hoursInput = screen.getByRole('textbox', { name: 'Hours' });
    await user.clear(hoursInput);
    await user.type(hoursInput, 'abc');
    await user.click(screen.getByRole('button', { name: 'Post time' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('Enter a number.');
    expect(client.execute).not.toHaveBeenCalled();
  });

  it('SF9: renders read-only notice and hides Post buttons when user lacks posting permissions', async () => {
    setup({ permitted: [] });
    await screen.findByRole('heading', { level: 2, name: /MO-1 — TABLE/ });
    expect(screen.getByText(/Read-only/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Post time' })).not.toBeInTheDocument();
  });

  it('SF10: renders heading, tabs, and buttons in Estonian', async () => {
    setup({ locale: 'et' });
    expect(await screen.findByRole('heading', { level: 1, name: 'Tootmistsehhi terminal' })).toBeInTheDocument();
    expect(await screen.findByRole('tab', { name: 'Tööaeg' })).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: 'Materjalikulu' })).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: 'Toodang' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Konteeri tööaeg' })).toBeInTheDocument();
  });
});
