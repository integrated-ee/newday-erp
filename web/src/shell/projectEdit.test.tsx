import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { act, screen, waitFor, within } from '@testing-library/react';
import { createMemoryRouter, RouterProvider } from 'react-router';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { Company } from '../api/client';
import type { AuthUser } from '../auth/auth';
import type { RecordData } from '../contracts/types';
import { formatDate } from '../format/date';
import { trimDecimal } from '../format/decimal';
import { fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import type { ViewDefinition } from '../views/viewDefinition';
import { RecordActionPage } from './pages';
import type { Session } from './session';

// Spec docs/specs/slice-3/services.md §11, J77 and J80 (#352), on the REAL generated contracts: Villem opened WEB-1, chose
// Edit and got "Change project" with empty Tasks, Budget, Billing plan, Resource prices and Dimensions grids and empty
// dates; the simulation said project.tasks-required, because an empty grid is sent as an empty list and a given list
// replaces the stored one. Edit must open the project as it is, so Add line adds to it and an unchanged submit changes
// nothing. The project record and its Edit action come from contracts/ui-metadata.json (generated from the C# records);
// the record's values are what GET /records/project/WEB-1 returns per J75.

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('./session', () => ({ useSession: () => session.value }));

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));
const company: Company = { id: 'c1', name: 'Demo OÜ', baseCurrency: 'EUR', timeZone: 'Europe/Tallinn' };

const R1 = '00000000-0000-4000-8000-0000000000a1';
const R2 = '00000000-0000-4000-8000-0000000000a2';
const mari = { id: R1, label: 'Mari Maasikas' };
const jaan = { id: R2, label: 'Jaan Tamm' };

const tasks = [
  { code: 'ANALYSIS', name: 'Analysis', billable: true },
  { code: 'DEV', name: 'Development', billable: true },
  { code: 'PM', name: 'Project management', billable: false },
];
const analysisLine = { taskCode: 'ANALYSIS', resourceId: mari, description: 'Analysis', quantity: '20', unitCost: '30.00', unitPrice: '80.00' };
const devLine = { taskCode: 'DEV', resourceId: jaan, description: 'Development', quantity: '80', unitCost: '25.50', unitPrice: '65.00' };
/** The PM line has no resource (spec §11 givens). */
const statusLine = { taskCode: 'PM', resourceId: null, description: 'Status meetings', quantity: '10', unitCost: '30.00', unitPrice: '0.00' };

/** WEB-1 as its record returns it (J75): version 4, dates, three budget lines, a project price for R1, dimension PROJECT = WEB. */
const web1: RecordData = {
  id: 'WEB-1',
  entity: 'project',
  stream: 'projects.project/c1:WEB-1',
  version: 4,
  values: {
    code: 'WEB-1',
    name: 'Acme web shop',
    customer: { id: '00000000-0000-4000-8000-00000000c0c1', label: 'Acme OÜ' },
    billingMethod: 'time-and-materials',
    hasBillingPlan: 'false',
    productGroup: 'SERVICES',
    taxCategory: 'STANDARD',
    startDate: '2026-11-01',
    endDate: '2026-12-31',
    budgetCost: '2940.00',
    budgetValue: '6800.00',
    tasks,
    budget: [analysisLine, devLine, statusLine],
    billingPlan: [],
    resourcePrices: [{ resourceId: mari, unitPrice: '85.00' }],
    dimensions: [{ dimension: 'PROJECT', value: 'WEB' }],
    invoices: [],
  },
};

/** The same project without the resource-less line, so the prefill is proven apart from J77's null resource. */
const web1Resourced: RecordData = { ...web1, values: { ...web1.values, budget: [analysisLine, devLine] } };

/** FIX-1 with F1 invoiced on SI-1 (J77): the record's plan lines carry completedOn and invoiceNo, which the command does not take. */
const fix1: RecordData = {
  id: 'FIX-1',
  entity: 'project',
  stream: 'projects.project/c1:FIX-1',
  version: 1,
  values: {
    code: 'FIX-1',
    name: 'Acme support contract',
    customer: { id: '00000000-0000-4000-8000-00000000c0c1', label: 'Acme OÜ' },
    billingMethod: 'fixed-price',
    hasBillingPlan: 'true',
    productGroup: 'SERVICES',
    taxCategory: 'STANDARD',
    startDate: null,
    endDate: null,
    tasks: [{ code: 'DEV', name: 'Development', billable: true }],
    budget: [],
    billingPlan: [
      { code: 'F1', description: 'November instalment', amount: '5000.00', date: '2026-11-30', completedOn: null, invoiceNo: 'SI-1' },
      { code: 'F2', description: 'December instalment', amount: '5000.00', date: '2026-12-31', completedOn: null, invoiceNo: null },
    ],
    resourcePrices: [],
    dimensions: [],
    invoices: [],
  },
};

/** "Change project" as J80 specifies it: the create form's sections and titles. */
const updateView: ViewDefinition = {
  id: 'project.update',
  version: 1,
  kind: 'form',
  title: { en: 'Change project', et: 'Muuda projekti' },
  command: 'project.update',
  sections: [
    { id: 'project', columns: 2, fields: [{ field: 'projectCode' }, { field: 'name' }, { field: 'startDate' }, { field: 'endDate' }] },
    { id: 'tasks', title: { en: 'Tasks', et: 'Ülesanded' }, columns: 1, fields: [{ field: 'tasks' }] },
    { id: 'budget', title: { en: 'Budget', et: 'Eelarve' }, columns: 1, fields: [{ field: 'budget' }] },
    { id: 'plan', title: { en: 'Billing plan', et: 'Arveldusplaan' }, columns: 1, fields: [{ field: 'billingPlan' }] },
    { id: 'prices', title: { en: 'Prices and dimensions', et: 'Hinnad ja dimensioonid' }, columns: 1, fields: [{ field: 'resourcePrices' }, { field: 'dimensions' }] },
  ],
};

function edit(record: RecordData, views: ViewDefinition[] = []) {
  const client = fakeClient();
  client.getRecord.mockResolvedValue(record);
  auth.user = { id: 'u1', name: 'Villem', email: 'villem@dev', tenant: 'dev', scopes: [], accessToken: 'dev:villem@dev' };
  session.value = { client, catalog, views, companies: [company], company, switchCompany: () => {}, commandLabel: (name) => name };
  const router = createMemoryRouter([{ path: '/records/:entity/:id/do/:command', element: <RecordActionPage /> }], {
    initialEntries: [`/records/project/${record.id}/do/project.update`],
  });
  const utils = renderIn(<RouterProvider router={router} />);
  return { client, ...utils };
}

const settle = () => act(() => new Promise<void>((r) => setTimeout(r, 50)));

/** The grid of a list, by its label (the lines editor is a group named after the field). */
async function grid(name: string) {
  const groups = await screen.findAllByRole('group', { name });
  const editor = groups.find((g) => g.tagName !== 'FIELDSET');
  if (!editor) throw new Error(`no ${name} grid`);
  return editor;
}

const cell = (scope: HTMLElement, label: string, line: number) => within(scope).getByLabelText(`${label}, Line ${line}`);

/** The last simulation of project.update, as sent. */
async function simulatedPayload(client: ReturnType<typeof fakeClient>) {
  await waitFor(() => expect(client.simulate, 'the simulation must run on opening, without a field being touched').toHaveBeenCalled());
  await settle();
  const [command, payload] = client.simulate.mock.calls.at(-1)!;
  expect(command).toBe('project.update');
  return payload;
}

/** Decimals compared by value ("30.00" and 30 are the same amount); everything else as sent. */
function byValue(lines: unknown, decimals: string[]): Record<string, unknown>[] {
  expect(Array.isArray(lines), `a list must be sent as an array, got ${JSON.stringify(lines)}`).toBe(true);
  return (lines as Record<string, unknown>[]).map((line) =>
    Object.fromEntries(Object.entries(line).map(([k, v]) => [k, decimals.includes(k) && v !== null && v !== undefined ? trimDecimal(String(v)) : v])),
  );
}

describe('J77: Edit opens "Change project" showing the project as it is (#352)', () => {
  it('every task is in the Tasks grid', async () => {
    edit(web1);
    await screen.findByRole('heading', { name: 'Change project' });
    const grid1 = await grid('Tasks');

    await waitFor(() => expect(cell(grid1, 'Code', 1)).toHaveValue('ANALYSIS'));
    expect([1, 2, 3].map((n) => [(cell(grid1, 'Code', n) as HTMLInputElement).value, (cell(grid1, 'Name', n) as HTMLInputElement).value])).toEqual([
      ['ANALYSIS', 'Analysis'],
      ['DEV', 'Development'],
      ['PM', 'Project management'],
    ]);
    expect(within(grid1).queryByLabelText('Code, Line 4')).not.toBeInTheDocument();
  });

  it('every budget line is in the Budget grid, its resource shown by name and none on the PM line', async () => {
    edit(web1);
    const budget = await grid('Budget');

    await waitFor(() => expect(cell(budget, 'Description', 1)).toHaveValue('Analysis'));
    expect(cell(budget, 'Resource', 1)).toHaveValue('Mari Maasikas');
    expect(cell(budget, 'Description', 2)).toHaveValue('Development');
    expect(cell(budget, 'Resource', 2)).toHaveValue('Jaan Tamm');
    expect(cell(budget, 'Description', 3)).toHaveValue('Status meetings');
    expect(cell(budget, 'Resource', 3)).toHaveValue('');
  });

  it('the resource price shows Mari by name with 85.00; the dimension PROJECT = WEB', async () => {
    edit(web1);
    const prices = await grid('Resource prices');
    const dimensions = await grid('Dimensions');

    await waitFor(() => expect(cell(prices, 'Resource', 1)).toHaveValue('Mari Maasikas'));
    expect(cell(prices, 'Unit price', 1)).toHaveValue('85.00');
    expect(cell(dimensions, 'Dimension', 1)).toHaveValue('PROJECT');
    expect(cell(dimensions, 'Value', 1)).toHaveValue('WEB');
  });

  it('both dates are filled in', async () => {
    edit(web1);

    await waitFor(() => expect(screen.getByLabelText(/^Start date/)).toHaveValue(formatDate('2026-11-01', 'en')));
    expect(screen.getByLabelText(/^End date/)).toHaveValue(formatDate('2026-12-31', 'en'));
  });

  it('the simulation on opening gets every list, both dates and the version, as the record has them, in the command\'s shapes', async () => {
    // [SCENARIO] J77: what was `tasks: []` (project.tasks-required) is the project's tasks; references go as ids.
    const { client } = edit(web1Resourced);

    const payload = await simulatedPayload(client);

    expect(payload['projectCode']).toBe('WEB-1');
    expect(payload['name']).toBe('Acme web shop');
    expect(payload['expectedVersion'], 'the version on screen, for optimistic concurrency').toBe(4);
    expect(payload['startDate']).toBe('2026-11-01');
    expect(payload['endDate']).toBe('2026-12-31');
    expect(payload['tasks']).toEqual(tasks);
    expect(byValue(payload['budget'], ['quantity', 'unitCost', 'unitPrice'])).toEqual([
      { taskCode: 'ANALYSIS', resourceId: R1, description: 'Analysis', quantity: '20', unitCost: '30', unitPrice: '80' },
      { taskCode: 'DEV', resourceId: R2, description: 'Development', quantity: '80', unitCost: '25.5', unitPrice: '65' },
    ]);
    expect(byValue(payload['resourcePrices'], ['unitPrice'])).toEqual([{ resourceId: R1, unitPrice: '85' }]);
    expect(payload['dimensions']).toEqual([{ dimension: 'PROJECT', value: 'WEB' }]);
    expect(payload['billingPlan']).toEqual([]);
  });

  it('a budget line without a resource does not stop the simulation and is sent with resourceId null', async () => {
    // [SCENARIO] J77: the command's budget line requires the resourceId member but allows null ("optional resource",
    // spec Model). An Edit of a project with such a line must still simulate, and must not invent or drop the member.
    const { client } = edit(web1);

    const payload = await simulatedPayload(client);

    const budget = payload['budget'] as Record<string, unknown>[];
    expect(budget).toHaveLength(3);
    expect(budget[2]).toHaveProperty('resourceId', null);
    expect(budget[2]).toMatchObject({ taskCode: 'PM', description: 'Status meetings' });
  });

  it('on FIX-1 with F1 invoiced the billing plan is F1 and F2 as stored, with only the fields the command takes', async () => {
    // [SCENARIO] J77: completedOn and invoiceNo are shown on the record but are not part of project.update; sending them
    // would be refused by the strict contract reader.
    const { client } = edit(fix1);

    const payload = await simulatedPayload(client);

    expect(byValue(payload['billingPlan'], ['amount'])).toEqual([
      { code: 'F1', description: 'November instalment', amount: '5000', date: '2026-11-30' },
      { code: 'F2', description: 'December instalment', amount: '5000', date: '2026-12-31' },
    ]);
    expect(payload['tasks']).toEqual([{ code: 'DEV', name: 'Development', billable: true }]);
    expect(payload['budget']).toEqual([]);
  });

  it('Add line under Budget adds a fourth line after the three, which stay as they are', async () => {
    // [SCENARIO] J77/J79: Villem wanted to add one budget line without retyping the others.
    const { user } = edit(web1);
    const budget = await grid('Budget');
    await waitFor(() => expect(cell(budget, 'Description', 3)).toHaveValue('Status meetings'));

    await user.click(within(budget).getByRole('button', { name: 'Add line' }));

    expect(cell(budget, 'Description', 4)).toHaveValue('');
    expect([1, 2, 3].map((n) => (cell(budget, 'Description', n) as HTMLInputElement).value)).toEqual(['Analysis', 'Development', 'Status meetings']);
    expect(cell(budget, 'Resource', 1)).toHaveValue('Mari Maasikas');
  });
});

describe('J80: with the Change project view, the grids sit under the create form\'s headings (#352)', () => {
  it('Tasks, Budget, Billing plan and Prices and dimensions are visible section headings over the prefilled grids', async () => {
    edit(web1, [updateView]);
    await screen.findByRole('heading', { name: 'Change project' });

    const section = (name: string) => screen.getAllByRole('group', { name }).find((g) => g.tagName === 'FIELDSET');
    await waitFor(() => expect(section('Tasks')).toBeDefined());
    for (const name of ['Tasks', 'Budget', 'Billing plan', 'Prices and dimensions']) {
      const fieldset = section(name);
      expect(fieldset, `a visible "${name}" heading`).toBeDefined();
      expect(within(fieldset!).getByText(name, { selector: 'legend' })).toBeVisible();
    }
    await waitFor(() => expect(within(section('Tasks')!).getByLabelText('Code, Line 1')).toHaveValue('ANALYSIS'));
    expect(within(section('Prices and dimensions')!).getByLabelText('Resource, Line 1')).toHaveValue('Mari Maasikas');
  });
});
