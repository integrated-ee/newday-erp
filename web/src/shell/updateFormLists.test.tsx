import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { act, screen, waitFor, within } from '@testing-library/react';
import { createMemoryRouter, RouterProvider } from 'react-router';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { Company } from '../api/client';
import { serializeCommand } from '../api/serialize';
import type { AuthUser } from '../auth/auth';
import type { CommandMeta, RecordData } from '../contracts/types';
import { trimDecimal } from '../format/decimal';
import type { ViewDefinition } from '../views/viewDefinition';
import { fakeClient, result } from '../test/fixtures';
import { rentRecord, updateRecurringJournalView } from '../test/recurringJournalFixtures';
import { renderIn } from '../test/render';
import type { LookupOption } from '../widgets/types';
import { CommandPage, RecordActionPage } from './pages';
import type { Session } from './session';

// Issues #391 and #360 (items 1 and 3), end to end on the REAL generated contracts (contracts/ui-metadata.json): the
// Ctrl+K page (`/commands/:name`, CommandPage) and a record's Edit (`/records/:entity/:id/do/:command`,
// RecordActionPage). Builds on spec docs/specs/slice-3/services.md §11 (J75–J80, open question 17, #352),
// docs/specs/recurring-journal-ui.md §4.2 (RJ48–RJ51, #366) and docs/specs/form-usability.md (decision 9, blank lines
// are left out; F30, required marks still send). No spec row covers these issues yet; the scenarios, stated here so
// the PR can quote them:
//
// UL1 (#391) Given "Change recurring journal" opened from Ctrl+K with no prefill. When the person picks RENT, changes
//     only the description and saves. Then journal.update-recurring is simulated and executed with code and
//     description and NO `lines` member. (Before: `lines: []`, refused journal.no-lines.)
// UL2 (#360 item 1) Given "Change project" opened from Ctrl+K. When the person picks WEB-1 and changes only the name.
//     Then project.update carries none of tasks, budget, billingPlan, resourcePrices, dimensions.
// UL3 (#360 item 1) As UL2, but the person also fills in one task TEST "Testing". Then `tasks` is that task and the
//     other four lists are still left out. (Before: budget, resource prices and dimensions cleared without warning.)
// UL4 (#360 item 1, "the same applies to contract.update") Given "Change contract" from Ctrl+K. When the person picks
//     CT-1 and changes only the description. Then contract.update carries no `lines`.
// UL5 (#360, #391) Given an Edit prefilled from the record (RENT's two lines; WEB-1's resource price). When the person
//     removes every line of that list and saves. Then that list IS sent, as []: it had lines when the form opened.
// UL6 (#360 item 3) Given WEB-1 whose stored PM budget line has an empty description (""). When Edit opens and is saved
//     unchanged. Then the save, and the simulation of that same payload, send that line with `description: ""` (a
//     required text member keeps "" in the prefill instead of being dropped), every other member as stored.

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('./session', () => ({ useSession: () => session.value }));

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));
const company: Company = { id: 'c1', name: 'Demo OÜ', baseCurrency: 'EUR', timeZone: 'Europe/Tallinn' };

type Client = ReturnType<typeof fakeClient>;
type User = ReturnType<typeof renderIn>['user'];
type Payload = Record<string, unknown>;

function command(name: string): CommandMeta {
  const found = catalog.commands.find((c) => c.name === name);
  if (!found) throw new Error(`the real metadata has no command ${name}`);
  return found;
}

/** Renders the app's page for `path` (the Ctrl+K page or a record action) in a signed-in session. */
function open(path: string, client: Client, views: ViewDefinition[] = []) {
  client.execute.mockResolvedValue(result({ status: 'committed' }));
  auth.user = { id: 'u1', name: 'Villem', email: 'villem@dev', tenant: 'dev', scopes: [], accessToken: 'dev:villem@dev' };
  session.value = {
    client,
    catalog,
    views,
    companies: [company],
    company,
    switchCompany: () => {},
    commandLabel: (name) => catalog.commands.find((c) => c.name === name)?.label.en ?? name,
  };
  const router = createMemoryRouter(
    [
      { path: '/commands/:name', element: <CommandPage /> },
      { path: '/records/:entity/:id/do/:command', element: <RecordActionPage /> },
    ],
    { initialEntries: [path] },
  );
  return renderIn(<RouterProvider router={router} />);
}

/** The lookup of `entity` offers exactly `option` (what Ctrl+K's form picks the record from). */
function offers(client: Client, entity: string, option: LookupOption) {
  client.lookup.mockImplementation(async (e, text) =>
    e === entity && `${option.label} ${option.detail ?? ''}`.toLowerCase().includes(text.toLowerCase()) ? [option] : [],
  );
}

async function pick(user: User, label: RegExp, text: string) {
  const combo = await screen.findByRole('combobox', { name: label });
  await user.clear(combo);
  await user.type(combo, text);
  await user.click(await screen.findByRole('option', { name: new RegExp(text) }));
}

const settle = () => act(() => new Promise<void>((r) => setTimeout(r, 50)));

/** The body the server gets for a payload: what api/http.ts sends (serializeCommand). */
function wire(name: string, payload: Payload): Payload {
  return JSON.parse(serializeCommand(command(name), payload)) as Payload;
}

/** The one executed command's body; the form simulates exactly it before executing (RJ54). */
async function executedBody(client: Client, name: string): Promise<Payload> {
  await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
  const [sent, payload] = client.execute.mock.calls[0]!;
  expect(sent).toBe(name);
  return wire(name, payload as Payload);
}

/** The last simulation's body. */
function lastSimulatedBody(client: Client, name: string): Payload {
  const call = client.simulate.mock.calls.at(-1);
  expect(call, `${name} must be simulated before it is executed`).toBeDefined();
  expect(call![0]).toBe(name);
  return wire(name, call![1] as Payload);
}

function expectLeftOut(body: Payload, members: readonly string[], why: string) {
  for (const member of members) {
    expect(Object.hasOwn(body, member), `${member}: ${JSON.stringify(body[member])} sent although ${why}`).toBe(false);
  }
}

/** The lines editor of a list, by its label (the grid is a group named after the field; a designed section is a FIELDSET). */
async function grid(name: string) {
  const groups = await screen.findAllByRole('group', { name });
  const editor = groups.find((g) => g.tagName !== 'FIELDSET');
  if (!editor) throw new Error(`no ${name} grid`);
  return editor;
}

const projectLists = ['tasks', 'budget', 'billingPlan', 'resourcePrices', 'dimensions'] as const;

describe('UL1: Ctrl+K "Change recurring journal" without prefill (#391)', () => {
  it('changing only the description sends no lines member, in the simulation and in the save', async () => {
    // [SCENARIO] UL1, the steps of #391: before, the form sent lines: [] and the server refused it with journal.no-lines.
    const client = fakeClient();
    offers(client, 'recurring-journal', { id: 'RENT', label: 'RENT', detail: 'Office rent' });
    const { user } = open('/commands/journal.update-recurring', client, [updateRecurringJournalView]);
    await screen.findByRole('heading', { name: 'Change recurring journal' });

    await pick(user, /^Code/, 'RENT');
    await user.type(screen.getByRole('textbox', { name: /^Description(?!, Line)/ }), 'Office and parking rent');
    await user.tab();
    await settle();
    await user.click(screen.getByRole('button', { name: 'Change recurring journal' }));

    const body = await executedBody(client, 'journal.update-recurring');
    expect(body['code']).toBe('RENT');
    expect(body['description']).toBe('Office and parking rent');
    expectLeftOut(body, ['lines'], 'the form never showed a line: [] replaces the template\'s lines (journal.no-lines)');
    expectLeftOut(lastSimulatedBody(client, 'journal.update-recurring'), ['lines'], 'the simulation must check what is saved');
  });
});

describe('UL2–UL3: Ctrl+K "Change project" without prefill (#360 item 1)', () => {
  function openBlank() {
    const client = fakeClient();
    offers(client, 'project', { id: 'WEB-1', label: 'WEB-1', detail: 'Acme web shop' });
    return { client, ...open('/commands/project.update', client) };
  }

  it('UL2 changing only the name sends none of the five lists', async () => {
    const { user, client } = openBlank();
    await screen.findByRole('heading', { name: 'Change project' });

    await pick(user, /^Project/, 'WEB-1');
    await user.type(screen.getByRole('textbox', { name: /^Name(?!, Line)/ }), 'Acme web shop 2026');
    await user.tab();
    await settle();
    await user.click(screen.getByRole('button', { name: 'Change project' }));

    const body = await executedBody(client, 'project.update');
    expect(body['projectCode']).toBe('WEB-1');
    expect(body['name']).toBe('Acme web shop 2026');
    expectLeftOut(body, projectLists, 'the blank form never showed the project\'s lines: a given list replaces the stored one');
    expectLeftOut(lastSimulatedBody(client, 'project.update'), projectLists, 'the simulation must check what is saved');
  });

  it('UL3 filling in one task sends that task and still leaves the budget, billing plan, prices and dimensions out', async () => {
    // [SCENARIO] UL3, #360 item 1: "If a person fills in tasks on a blank form, the budget, resource prices and dimensions
    // are cleared without warning."
    const { user, client } = openBlank();
    await screen.findByRole('heading', { name: 'Change project' });
    await pick(user, /^Project/, 'WEB-1');

    const tasks = await grid('Tasks');
    if (!within(tasks).queryByLabelText(/^Code, Line 1/)) await user.click(within(tasks).getByRole('button', { name: 'Add line' }));
    await user.type(within(tasks).getByLabelText(/^Code, Line 1/), 'TEST');
    await user.type(within(tasks).getByLabelText(/^Name, Line 1/), 'Testing');
    await user.tab();
    await settle();
    await user.click(screen.getByRole('button', { name: 'Change project' }));

    const body = await executedBody(client, 'project.update');
    const sentTasks = body['tasks'] as Payload[];
    expect(Array.isArray(sentTasks), `tasks must be sent, got ${JSON.stringify(body['tasks'])}`).toBe(true);
    expect(sentTasks).toHaveLength(1);
    expect(sentTasks[0]).toMatchObject({ code: 'TEST', name: 'Testing' });
    expectLeftOut(body, ['budget', 'billingPlan', 'resourcePrices', 'dimensions'], 'the person filled in only tasks');
  });
});

describe('UL4: Ctrl+K "Change contract" without prefill (#360: the same applies to contract.update)', () => {
  it('changing only the description sends no lines member', async () => {
    const client = fakeClient();
    offers(client, 'contract', { id: 'CT-1', label: 'CT-1', detail: 'Hosting and support' });
    const { user } = open('/commands/contract.update', client);
    await screen.findByRole('heading', { name: 'Change contract' });

    await pick(user, /^Contract/, 'CT-1');
    await user.type(screen.getByRole('textbox', { name: /^Description(?!, Line)/ }), 'Hosting, support and backups');
    await user.tab();
    await settle();
    await user.click(screen.getByRole('button', { name: 'Change contract' }));

    const body = await executedBody(client, 'contract.update');
    expect(body['code']).toBe('CT-1');
    expect(body['description']).toBe('Hosting, support and backups');
    expectLeftOut(body, ['lines'], 'the blank form never showed the contract\'s lines: given lines replace the stored ones');
    expectLeftOut(lastSimulatedBody(client, 'contract.update'), ['lines'], 'the simulation must check what is saved');
  });
});

// --- Edit (prefilled from the record) ----------------------------------------------------------------------------------

const R1 = '00000000-0000-4000-8000-0000000000a1';
const R2 = '00000000-0000-4000-8000-0000000000a2';
const tasks = [
  { code: 'ANALYSIS', name: 'Analysis', billable: true },
  { code: 'DEV', name: 'Development', billable: true },
  { code: 'PM', name: 'Project management', billable: false },
];
const analysisLine = { taskCode: 'ANALYSIS', resourceId: { id: R1, label: 'Mari Maasikas' }, description: 'Analysis', quantity: '20', unitCost: '30.00', unitPrice: '80.00' };
const devLine = { taskCode: 'DEV', resourceId: { id: R2, label: 'Jaan Tamm' }, description: 'Development', quantity: '80', unitCost: '25.50', unitPrice: '65.00' };

/** WEB-1 as GET /records/project/WEB-1 returns it (spec services J75), version 4, with the given budget. */
function web1(budget: Payload[]): RecordData {
  return {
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
      budgetCost: '2640.00',
      budgetValue: '6800.00',
      tasks,
      budget,
      billingPlan: [],
      resourcePrices: [{ resourceId: { id: R1, label: 'Mari Maasikas' }, unitPrice: '85.00' }],
      dimensions: [{ dimension: 'PROJECT', value: 'WEB' }],
      invoices: [],
    },
  };
}

/** Lines with decimals compared by value ("30.00" and 30 are the same amount). */
function byValue(lines: unknown, decimals: string[]): Payload[] {
  expect(Array.isArray(lines), `a list must be sent as an array, got ${JSON.stringify(lines)}`).toBe(true);
  return (lines as Payload[]).map((line) =>
    Object.fromEntries(Object.entries(line).map(([k, v]) => [k, decimals.includes(k) && v !== null && v !== undefined ? trimDecimal(String(v)) : v])),
  );
}

/** A Debit or Credit cell's amount by value ("500.00" and "500" are the same). */
const amountIn = (name: string) => trimDecimal((screen.getByLabelText(new RegExp(`^${name}`)) as HTMLInputElement).value);

async function removeEveryLine(user: User, scope: HTMLElement, lines: number) {
  for (let i = 0; i < lines; i++) {
    const removes = within(scope).getAllByRole('button', { name: /^Remove line/ });
    await user.click(removes[0]!);
  }
}

describe('UL5: a list emptied by the person on a prefilled Edit is sent as [] (#360, #391)', () => {
  it('RENT: both lines removed, "Change recurring journal" sends lines: []', async () => {
    const client = fakeClient();
    client.getRecord.mockResolvedValue(rentRecord(3));
    const { user } = open('/records/recurring-journal/RENT/do/journal.update-recurring', client, [updateRecurringJournalView]);
    await waitFor(() => expect(amountIn('Debit, Line 1')).toBe('500'));
    expect(amountIn('Credit, Line 2')).toBe('500');

    await removeEveryLine(user, screen.getByRole('form', { name: 'Change recurring journal' }), 2);
    await waitFor(() => expect(screen.queryByLabelText(/^Debit, Line 2/)).not.toBeInTheDocument());
    expect(screen.queryByLabelText(/^Debit, Line 1/) ? amountIn('Debit, Line 1') : '', 'line 1 is gone or blank').toBe('');
    await settle();
    await user.click(screen.getByRole('button', { name: 'Change recurring journal' }));

    const body = await executedBody(client, 'journal.update-recurring');
    expect(Object.hasOwn(body, 'lines'), 'the person removed the template\'s lines: that is said, not dropped').toBe(true);
    expect(body['lines']).toEqual([]);
    expect(body['expectedVersion']).toBe(3);
  });

  it('WEB-1: its only resource price removed, "Change project" sends resourcePrices: [] and every other list as stored', async () => {
    const client = fakeClient();
    client.getRecord.mockResolvedValue(web1([analysisLine, devLine]));
    const { user } = open('/records/project/WEB-1/do/project.update', client);
    const prices = await grid('Resource prices');
    await waitFor(() => expect(within(prices).getByLabelText(/^Unit price, Line 1/)).toHaveValue('85.00'));

    await removeEveryLine(user, prices, 1);
    await waitFor(() => expect(within(prices).queryByDisplayValue('85.00')).not.toBeInTheDocument());
    await settle();
    await user.click(screen.getByRole('button', { name: 'Change project' }));

    const body = await executedBody(client, 'project.update');
    expect(Object.hasOwn(body, 'resourcePrices'), 'the person removed the project price: that is said, not dropped').toBe(true);
    expect(body['resourcePrices']).toEqual([]);
    expect(body['tasks']).toEqual(tasks);
    expect(byValue(body['budget'], ['quantity', 'unitCost', 'unitPrice'])).toEqual([
      { taskCode: 'ANALYSIS', resourceId: R1, description: 'Analysis', quantity: '20', unitCost: '30', unitPrice: '80' },
      { taskCode: 'DEV', resourceId: R2, description: 'Development', quantity: '80', unitCost: '25.5', unitPrice: '65' },
    ]);
    expect(body['dimensions']).toEqual([{ dimension: 'PROJECT', value: 'WEB' }]);
  });
});

describe('UL6: a stored empty required text goes back as "" (#360 item 3)', () => {
  /** The PM budget line as stored: its description is empty. */
  const emptyDescription = { taskCode: 'PM', resourceId: null, description: '', quantity: '10', unitCost: '30.00', unitPrice: '0.00' };

  it('Edit saved unchanged sends the PM budget line with description "" and its other members as stored', async () => {
    // [SCENARIO] UL6: the prefill dropped "" (isEmpty), so the line went out without its required description and the
    // Edit was refused until the person typed one. "Required." may still be marked (F30); the command is sent.
    const client = fakeClient();
    client.getRecord.mockResolvedValue(web1([analysisLine, devLine, emptyDescription]));
    const { user } = open('/records/project/WEB-1/do/project.update', client);
    const budget = await grid('Budget');
    await waitFor(() => expect(within(budget).getByLabelText(/^Description, Line 1/)).toHaveValue('Analysis'));
    expect(within(budget).getByLabelText(/^Description, Line 3/)).toHaveValue('');
    await settle();

    await user.click(screen.getByRole('button', { name: 'Change project' }));

    const sent = byValue((await executedBody(client, 'project.update'))['budget'], ['quantity', 'unitCost', 'unitPrice']);
    expect(sent).toHaveLength(3);
    expect(Object.hasOwn(sent[2]!, 'description'), `the line went out without its required description: ${JSON.stringify(sent[2])}`).toBe(true);
    expect(sent[2]).toEqual({ taskCode: 'PM', resourceId: null, description: '', quantity: '10', unitCost: '30', unitPrice: '0' });
    expect(sent.map((l) => l['description'])).toEqual(['Analysis', 'Development', '']);
    expect(byValue(lastSimulatedBody(client, 'project.update')['budget'], ['quantity', 'unitCost', 'unitPrice']), 'the simulation checked what is saved').toEqual(sent);
  });
});
