import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { act, screen, waitFor, within } from '@testing-library/react';
import { createMemoryRouter, RouterProvider } from 'react-router';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { Company } from '../api/client';
import { serializeCommand } from '../api/serialize';
import type { AuthUser } from '../auth/auth';
import type { CommandMeta, RecordData } from '../contracts/types';
import { formatDate } from '../format/date';
import { trimDecimal } from '../format/decimal';
import { fakeClient, result } from '../test/fixtures';
import { renderIn } from '../test/render';
import type { ViewDefinition } from '../views/viewDefinition';
import { RecordActionPage } from './pages';
import type { Session } from './session';

// Issue #358 (services spec open question 20): the contract record's Edit (`contract.update`) prefilled only code,
// description and expectedVersion, so "Change contract" opened with an empty Lines grid, the class of #352 (spec
// docs/specs/slice-3/services.md §11, J75–J80). The same fix: the record carries every line field the command takes, the
// action prefills the full lists, a form view gives the form its section headings, an unchanged submit saves nothing
// (the server half: tests/NewDay.Modules.Contracts.Tests/ContractEditTests.cs). On the REAL generated contracts
// (contracts/ui-metadata.json); the record's values are what GET /records/contract/CT-1 returns once it carries the
// lines' dimensions. No spec row in docs/specs/slice-4/contracts.md yet; the scenarios, stated so the PR can quote them:
//
// CE-W1 Given CT-1 (version 4; L1 "Hosting" 1 × 49.90 SERVICES STANDARD with dimension PROJECT = WEB; L2 "Support hours"
//       5 × 60.00 SERVICES without tax category or dimensions; end date 31 Dec 2026; reference PO-4711). When Edit is
//       chosen. Then "Change contract" shows both lines in the Lines grid, the end date and the reference.
// CE-W2 The simulation on opening, without a field touched, sends code CT-1, the description, expectedVersion 4, the end
//       date, the reference and both lines in the command's line shape (only description, quantity, unitPrice,
//       productGroup, taxCategory, dimensions; L1 keeps its dimension though the grid does not show it, as RJ49).
// CE-W3 Saved unchanged, it executes exactly that (the server then saves nothing, C4 and ContractEditTests CE3).
// CE-W4 Add line adds a line 3 after the two, which keep their values.
// CE-W5 Both lines removed and saved: `lines` is sent as [] (#360: a list that had lines when the form opened is said
//       to be empty, not dropped; the server answers contract.lines-required, C4).
// CE-W6 With the contracts module's form view for contract.update: the lines sit under the create form's heading
//       "Lines", the header fields in a first section, as J80 for projects.

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('./session', () => ({ useSession: () => session.value }));

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));
const company: Company = { id: 'c1', name: 'Demo OÜ', baseCurrency: 'EUR', timeZone: 'Europe/Tallinn' };

function contractUpdate(): CommandMeta {
  const found = catalog.commands.find((c) => c.name === 'contract.update');
  if (!found) throw new Error('the real metadata has no command contract.update');
  return found;
}

type Payload = Record<string, unknown>;

const hosting = {
  description: 'Hosting',
  quantity: '1',
  unitPrice: '49.90',
  productGroup: 'SERVICES',
  taxCategory: 'STANDARD',
  dimensions: [{ dimension: 'PROJECT', value: 'WEB' }],
};
/** No tax category (the sales defaulter decides it on each invoice) and no dimensions. */
const support = { description: 'Support hours', quantity: '5', unitPrice: '60.00', productGroup: 'SERVICES', taxCategory: null, dimensions: null };

/** CT-1 as its record returns it (C39, plus every line field contract.update takes). */
const ct1: RecordData = {
  id: 'CT-1',
  entity: 'contract',
  stream: 'contracts.contract/c1:CT-1',
  version: 4,
  values: {
    code: 'CT-1',
    description: 'Hosting and support',
    customer: { id: '00000000-0000-4000-8000-00000000c0c1', label: 'Acme OÜ' },
    startDate: '2026-11-01',
    endDate: '2026-12-31',
    interval: 'monthly',
    timing: 'in-advance',
    currency: 'EUR',
    reference: 'PO-4711',
    lines: [hosting, support],
    indexations: [],
    periods: [],
    billingProblem: null,
  },
};

/** "Change contract" laid out like "New contract" (CE-W6): header fields, then the lines under the create form's heading. */
const updateView: ViewDefinition = {
  id: 'contract.update',
  version: 1,
  kind: 'form',
  title: { en: 'Change contract', et: 'Muuda lepingut' },
  command: 'contract.update',
  sections: [
    { id: 'contract', columns: 2, fields: [{ field: 'code' }, { field: 'description' }, { field: 'endDate' }, { field: 'reference' }, { field: 'billFrom' }] },
    { id: 'lines', title: { en: 'Lines', et: 'Read' }, columns: 1, fields: [{ field: 'lines' }] },
  ],
};

function edit(record: RecordData = ct1, views: ViewDefinition[] = []) {
  const client = fakeClient();
  client.getRecord.mockResolvedValue(record);
  client.execute.mockResolvedValue(result({ status: 'committed' }));
  auth.user = { id: 'u1', name: 'Villem', email: 'villem@dev', tenant: 'dev', scopes: [], accessToken: 'dev:villem@dev' };
  session.value = { client, catalog, views, companies: [company], company, switchCompany: () => {}, commandLabel: (name) => name };
  const router = createMemoryRouter([{ path: '/records/:entity/:id/do/:command', element: <RecordActionPage /> }], {
    initialEntries: [`/records/contract/${record.id}/do/contract.update`],
  });
  const utils = renderIn(<RouterProvider router={router} />);
  return { client, ...utils };
}

const settle = () => act(() => new Promise<void>((r) => setTimeout(r, 50)));

/** The lines editor (a group named after the field; a designed section is a FIELDSET of the same name). */
async function linesGrid() {
  const groups = await screen.findAllByRole('group', { name: 'Lines' });
  const editor = groups.find((g) => g.tagName !== 'FIELDSET');
  if (!editor) throw new Error('no Lines grid');
  return editor;
}

const cell = (scope: HTMLElement, label: string, line: number) => within(scope).getByLabelText(new RegExp(`^${label}, Line ${line}`));
const valueOf = (element: HTMLElement) => (element as HTMLInputElement).value;

/** What the server gets for a payload (api/http.ts serializes with serializeCommand). */
const wire = (payload: unknown): Payload => JSON.parse(serializeCommand(contractUpdate(), payload as Payload)) as Payload;

async function simulatedOnOpening(client: ReturnType<typeof fakeClient>): Promise<Payload> {
  await waitFor(() => expect(client.simulate, 'the simulation must run on opening, without a field being touched').toHaveBeenCalled());
  await settle();
  const [name, payload] = client.simulate.mock.calls.at(-1)!;
  expect(name).toBe('contract.update');
  return wire(payload);
}

/** Lines as sent, quantity and unit price by value (49.90 and 49.9 are the same). */
function linesOf(body: Payload): Payload[] {
  const lines = body['lines'];
  expect(Array.isArray(lines), `lines must be sent as the contract's lines, got ${JSON.stringify(lines)}`).toBe(true);
  return (lines as Payload[]).map((l) => ({
    ...l,
    ...(l['quantity'] !== undefined ? { quantity: trimDecimal(String(l['quantity'])) } : {}),
    ...(l['unitPrice'] !== undefined ? { unitPrice: trimDecimal(String(l['unitPrice'])) } : {}),
  }));
}

const commandLineMembers = ['description', 'quantity', 'unitPrice', 'productGroup', 'taxCategory', 'dimensions'];

function expectAsOnTheRecord(lines: Payload[]) {
  for (const line of lines) {
    expect(Object.keys(line).filter((k) => !commandLineMembers.includes(k)), `only contract.update's line members: ${JSON.stringify(line)}`).toEqual([]);
  }
  expect(lines).toHaveLength(2);
  expect(lines[0]).toEqual({ description: 'Hosting', quantity: '1', unitPrice: '49.9', productGroup: 'SERVICES', taxCategory: 'STANDARD', dimensions: [{ dimension: 'PROJECT', value: 'WEB' }] });
  expect(lines[1]).toMatchObject({ description: 'Support hours', quantity: '5', unitPrice: '60', productGroup: 'SERVICES' });
  expect(lines[1]!['taxCategory'] ?? null, 'L2 has no tax category: none is invented').toBeNull();
  expect((lines[1]!['dimensions'] as unknown[] | null | undefined) ?? [], 'L2 has no dimensions').toEqual([]);
}

describe('CE-W1: Edit opens "Change contract" showing the contract as it is (#358)', () => {
  it('both lines are in the Lines grid, in order, and no third', async () => {
    edit();
    await screen.findByRole('heading', { name: 'Change contract' });
    const grid = await linesGrid();

    await waitFor(() => expect(cell(grid, 'Description', 1)).toHaveValue('Hosting'));
    expect(trimDecimal(valueOf(cell(grid, 'Unit price', 1)))).toBe('49.9');
    expect(cell(grid, 'Description', 2)).toHaveValue('Support hours');
    expect(trimDecimal(valueOf(cell(grid, 'Quantity', 2)))).toBe('5');
    expect(trimDecimal(valueOf(cell(grid, 'Unit price', 2)))).toBe('60');
    expect(within(grid).queryByLabelText(/^Description, Line 3/)).not.toBeInTheDocument();
  });

  it('the end date and the reference are filled in', async () => {
    edit();
    await screen.findByRole('heading', { name: 'Change contract' });

    await waitFor(() => expect(screen.getByLabelText(/^End date/)).toHaveValue(formatDate('2026-12-31', 'en')));
    expect(screen.getByRole('textbox', { name: /^Reference/ })).toHaveValue('PO-4711');
  });
});

describe('CE-W2–CE-W3: what Edit simulates on opening and saves unchanged (#358)', () => {
  it('the simulation on opening gets the code, description, version, end date, reference and both lines in the command\'s shape', async () => {
    // [SCENARIO] CE-W2: what was an empty grid (no lines member) is the contract's lines.
    const { client } = edit();

    const body = await simulatedOnOpening(client);

    expect(body['code']).toBe('CT-1');
    expect(body['description']).toBe('Hosting and support');
    expect(body['expectedVersion'], 'the version on screen, for optimistic concurrency (C4)').toBe(4);
    expect(body['endDate']).toBe('2026-12-31');
    expect(body['reference']).toBe('PO-4711');
    expectAsOnTheRecord(linesOf(body));
  });

  it('saved unchanged, it executes exactly the lines it simulated, as on the record', async () => {
    // [SCENARIO] CE-W3
    const { user, client } = edit();
    await simulatedOnOpening(client);

    await user.click(screen.getByRole('button', { name: 'Change contract' }));

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    const [name, payload] = client.execute.mock.calls[0]!;
    expect(name).toBe('contract.update');
    const executed = wire(payload);
    expectAsOnTheRecord(linesOf(executed));
    expect(linesOf(executed), 'simulate and commit run the same payload').toEqual(linesOf(wire(client.simulate.mock.calls.at(-1)![1])));
    expect(executed['reference']).toBe('PO-4711');
    expect(executed['endDate']).toBe('2026-12-31');
    expect(executed['expectedVersion']).toBe(4);
  });
});

describe('CE-W4–CE-W5: changing the lines on Edit (#358, #360)', () => {
  it('Add line adds a line 3 after the two, which keep their values', async () => {
    // [SCENARIO] CE-W4 (J79 for projects)
    const { user } = edit();
    const grid = await linesGrid();
    await waitFor(() => expect(cell(grid, 'Description', 2)).toHaveValue('Support hours'));

    await user.click(within(grid).getByRole('button', { name: 'Add line' }));

    expect(cell(grid, 'Description', 3)).toHaveValue('');
    expect([1, 2].map((n) => valueOf(cell(grid, 'Description', n)))).toEqual(['Hosting', 'Support hours']);
  });

  it('both lines removed and saved: lines is sent as []', async () => {
    // [SCENARIO] CE-W5: the person said "no lines"; that is sent, and the server answers contract.lines-required.
    const { user, client } = edit();
    const grid = await linesGrid();
    await waitFor(() => expect(cell(grid, 'Description', 2)).toHaveValue('Support hours'));

    for (let i = 0; i < 2; i++) await user.click(within(grid).getAllByRole('button', { name: /^Remove line/ })[0]!);
    await waitFor(() => expect(within(grid).queryByDisplayValue('Support hours')).not.toBeInTheDocument());
    expect(within(grid).queryByDisplayValue('Hosting')).not.toBeInTheDocument();
    await settle();
    await user.click(screen.getByRole('button', { name: 'Change contract' }));

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    const body = wire(client.execute.mock.calls[0]![1]);
    expect(Object.hasOwn(body, 'lines'), 'emptied by the person: said, not dropped').toBe(true);
    expect(body['lines']).toEqual([]);
  });
});

describe('CE-W6: with the "Change contract" view, the lines sit under the create form\'s heading (#358)', () => {
  it('"Lines" is a visible section heading over the prefilled grid; code, description, end date, reference and bill from come first', async () => {
    edit(ct1, [updateView]);
    await screen.findByRole('heading', { name: 'Change contract' });

    const section = (name: string) => screen.getAllByRole('group', { name }).find((g) => g.tagName === 'FIELDSET');
    await waitFor(() => expect(section('Lines')).toBeDefined());
    expect(within(section('Lines')!).getByText('Lines', { selector: 'legend' })).toBeVisible();
    await waitFor(() => expect(within(section('Lines')!).getByLabelText(/^Description, Line 1/)).toHaveValue('Hosting'));
    expect(within(section('Lines')!).getByLabelText(/^Description, Line 2/)).toHaveValue('Support hours');
    for (const label of [/^End date/, /^Reference/, /^Bill from/]) {
      expect(within(section('Lines')!).queryByLabelText(label), `${label} belongs to the header section, not under Lines`).not.toBeInTheDocument();
      expect(screen.getByLabelText(label)).toBeInTheDocument();
    }
  });
});
