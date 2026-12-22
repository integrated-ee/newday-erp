import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import type { AuthUser } from '../auth/auth';
import type { Session } from '../shell/session';
import { AR40, AR_ENTRY_LINES, arGivens, arUnmapped, type ArWorld } from '../test/annualReportFixtures';
import { annualReportClient, FILER_SCOPES, renderAnnualReport, sessionWith } from '../test/annualReportPages';
import { UUID } from '../test/fixtures';
import { rowOf, rowTexts, userWith } from '../test/vatReturnPages';

// docs/specs/annual-report.md section 7, AR63 and AR64 (#89): the Mapping and Comparatives tabs of the Annual report page.

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('../shell/session', () => ({ useSession: () => session.value }));

const statement = (name = 'Balance sheet') => screen.findByRole('table', { name });

/** Renders the page over `world` and opens the tab `name`. */
async function openTab(name: string, world: ArWorld = arGivens(), options: { scopes?: readonly string[]; notPermitted?: readonly string[] } = {}) {
  const scopes = options.scopes ?? FILER_SCOPES;
  const client = annualReportClient(world);
  auth.user = userWith(scopes);
  session.value = sessionWith(client, scopes, options.notPermitted ?? []);
  const { user } = renderAnnualReport();
  await statement();
  await user.click(screen.getByRole('tab', { name }));
  const tab = within(await screen.findByRole('tabpanel', { name }));
  return { client, user, tab };
}

type Tab = Awaited<ReturnType<typeof openTab>>['tab'];

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(new Date('2027-03-15T10:00:00Z'));
});

afterEach(() => vi.useRealTimers());

describe('AR63 the mapping', () => {
  const picker = (tab: Tab, account: string) => tab.getByRole<HTMLSelectElement>('combobox', { name: `Line of account ${account}` });

  it('lists every account with its line, source and amount, and filters the unmapped ones with amounts', async () => {
    const world = arUnmapped();
    world.mapping = { '2950': 'CAPITAL' };
    const { client, user, tab } = await openTab('Mapping', world);

    const table = await tab.findByRole('table');

    expect(client.getAnnualReportMapping.mock.calls[0]!.slice(0, 3)).toEqual(['T-AR', '2026-01-01', 'demo']);
    expect(table.querySelectorAll('tbody tr')).toHaveLength(11);
    expect(picker(tab, '1000')).toHaveValue('CASH');
    expect(rowOf(table, '1000')).toHaveTextContent(/Bank.*Default/);
    expect(rowOf(table, '1000')).toHaveTextContent('2,840.00');
    expect(picker(tab, '2950')).toHaveValue('CAPITAL');
    expect(rowOf(table, '2950')).toHaveTextContent(/Company/);
    expect(picker(tab, '1700')).toHaveDisplayValue('No line');

    await user.click(tab.getByRole('checkbox', { name: 'Unmapped with amounts' }));

    expect([...table.querySelectorAll('tbody tr')].map((r) => rowTexts(r as HTMLTableRowElement)[0])).toEqual([expect.stringMatching(/^1700/)]);
  });

  it("offers an account only the lines of its category's statement, never a total", async () => {
    const { tab } = await openTab('Mapping');
    await tab.findByRole('table');

    const lines = (account: string) => [...picker(tab, account).options].map((o) => o.value).filter((v) => v !== '');

    expect(lines('1000')).toEqual(['CASH', 'RECEIVABLES', 'PAYABLES', 'CAPITAL', 'RETAINED', 'RESULT']);
    expect(lines('3000')).toEqual(['REVENUE', 'OTHER_INCOME', 'MATERIALS', 'STAFF']);
  });

  it('simulates only the changed row, shows what will be saved, commits it once and reloads the statements', async () => {
    const world = arUnmapped();
    world.mapping = { '2950': 'CAPITAL' };
    const { client, user, tab } = await openTab('Mapping', world);
    await tab.findByRole('table');

    await user.selectOptions(picker(tab, '1700'), 'RECEIVABLES');
    await user.click(tab.getByRole('button', { name: 'Save mapping' }));

    const dialog = await screen.findByRole('dialog', { name: 'Save this mapping?' });
    expect(client.simulate.mock.calls.map((c) => c.slice(0, 3))).toEqual([
      ['annual-report.set-mapping', { commandId: expect.stringMatching(UUID), definition: 'T-AR', rows: [{ account: '1700', line: 'RECEIVABLES' }] }, 'demo'],
    ]);
    expect(client.execute).not.toHaveBeenCalled();
    // The version to be saved: the new row and the row the company already had.
    expect(dialog).toHaveTextContent(/1700/);
    expect(dialog).toHaveTextContent(/2950/);
    const reads = client.getAnnualReport.mock.calls.length;
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));

    await waitFor(() => expect(client.getAnnualReport.mock.calls.length).toBeGreaterThan(reads));
    expect(client.execute.mock.calls.map((c) => c.slice(0, 3))).toEqual([client.simulate.mock.calls[0]!.slice(0, 3)]);
    await user.click(screen.getByRole('tab', { name: 'Statements' }));
    const table = await statement();
    await waitFor(() => expect(rowTexts(rowOf(table, 'Receivables')).slice(0, 2)).toEqual(['Receivables', '720.00']));
    expect(screen.queryByText(/feeds no line/)).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Download' })).toBeEnabled();
  });

  it("going back to no line sends a null line, which removes the company's row", async () => {
    const world = arGivens();
    world.accounts.push({ no: '1700', name: 'Equipment', category: 'asset', net: 0, defaultLine: null });
    world.mapping = { '1700': 'CASH' };
    const { client, user, tab } = await openTab('Mapping', world);
    await tab.findByRole('table');

    await user.selectOptions(picker(tab, '1700'), 'No line');
    await user.click(tab.getByRole('button', { name: 'Save mapping' }));

    await screen.findByRole('dialog', { name: 'Save this mapping?' });
    expect(client.simulate.mock.calls[0]![1]).toMatchObject({ rows: [{ account: '1700', line: null }] });
  });

  it('a change without an answer, then cancelled: the report and the mapping are read again', async () => {
    // The server saved it, the answer was lost: the page may not go on showing what was before.
    const world = arUnmapped();
    const { client, user, tab } = await openTab('Mapping', world);
    await tab.findByRole('table');
    client.execute.mockImplementationOnce(async () => {
      world.mapping = { '1700': 'RECEIVABLES' };
      throw new Error('network');
    });
    await user.selectOptions(picker(tab, '1700'), 'RECEIVABLES');
    await user.click(tab.getByRole('button', { name: 'Save mapping' }));
    const dialog = await screen.findByRole('dialog', { name: 'Save this mapping?' });
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));
    await within(dialog).findByText(/Sending again is safe/);
    const reports = client.getAnnualReport.mock.calls.length;
    const mappings = client.getAnnualReportMapping.mock.calls.length;

    await user.click(within(dialog).getByRole('button', { name: 'Cancel' }));

    await waitFor(() => expect(client.getAnnualReport.mock.calls.length).toBeGreaterThan(reports));
    await waitFor(() => expect(client.getAnnualReportMapping.mock.calls.length).toBeGreaterThan(mappings));
    await waitFor(() => expect(rowOf(screen.getByRole('tabpanel', { name: 'Mapping' }).querySelector('table')!, '1700')).toHaveTextContent(/Company/));
    await user.click(screen.getByRole('tab', { name: 'Statements' }));
    const table = await statement();
    await waitFor(() => expect(rowTexts(rowOf(table, 'Receivables'))[1]).toBe('720.00'));
    expect(client.execute).toHaveBeenCalledTimes(1);
  });

  it("heads the prior amounts with the books' prior fiscal year, not with the entered comparatives' dates", async () => {
    // The mapping's amounts are always from the books (2025-01-01 to 2025-12-31); the entered prior year has 18 months.
    const world = arGivens();
    world.accounts[0]!.priorNet = 12345;
    world.comparatives = { priorStart: '2024-07-01', amounts: AR40 };
    const { tab } = await openTab('Mapping', world);

    const table = await tab.findByRole('table');

    expect(rowOf(table, '1000')).toHaveTextContent('123.45');
    const headers = within(table)
      .getAllByRole('columnheader')
      .map((h) => h.textContent ?? '');
    expect(headers.filter((h) => h.includes('2025'))).toHaveLength(1);
    expect(headers.filter((h) => h.includes('2024'))).toEqual([]);
  });

  it('a person who may only read sees the mapping and no way to change or file', async () => {
    const { tab } = await openTab('Mapping', arGivens(), {
      scopes: ['reporting.read'],
      notPermitted: ['annual-report.set-mapping', 'annual-report.set-comparatives', 'annual-report.record-filing'],
    });

    expect(rowOf(await tab.findByRole('table'), '1000')).toHaveTextContent('Cash');
    expect(tab.queryByRole('button', { name: 'Save mapping' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Record filing' })).not.toBeInTheDocument();
  });
});

describe('AR64 the comparatives', () => {
  const input = (tab: Tab, label: string) => tab.getByRole('textbox', { name: label });

  function enter(tab: Tab, amounts: Record<string, string>) {
    for (const [label, value] of Object.entries(amounts)) {
      fireEvent.change(input(tab, label), { target: { value } });
      fireEvent.blur(input(tab, label));
    }
  }

  const total = (tab: Tab, label: string) => rowTexts(tab.getByRole<HTMLTableRowElement>('row', { name: new RegExp(`^${label}\\b`) })).at(-1);

  const TOTALS = ['Total assets', 'Total equity', 'Total liabilities and equity', 'Profit for the year'];

  const AR40_TYPED = { Cash: '900.00', Payables: '200.00', 'Share capital': '2,500.00', 'Retained earnings': '-1,900.00', 'Result for the year': '100.00', Revenue: '1000.00', Materials: '-900.00' };

  it('has an input for every mapped and year result line and none for a total', async () => {
    const { tab } = await openTab('Comparatives');

    for (const line of AR_ENTRY_LINES) expect(input(tab, line.en)).toBeInTheDocument();
    for (const label of TOTALS) expect(tab.queryByRole('textbox', { name: label })).not.toBeInTheDocument();
  });

  it('computes the totals and the balance check as the person types, without asking the server', async () => {
    const { client, user, tab } = await openTab('Comparatives');
    const reads = client.getAnnualReport.mock.calls.length;

    await user.type(input(tab, 'Cash'), '900');
    expect(total(tab, 'Total assets')).toBe('900.00');
    expect(tab.getByText('Total assets and Total liabilities and equity differ by 900.00.')).toBeInTheDocument();
    enter(tab, { ...AR40_TYPED, 'Retained earnings': '-2,000.00' });

    // AR42's figures: 900.00 against 800.00.
    expect(TOTALS.map((label) => total(tab, label))).toEqual(['900.00', '600.00', '800.00', '100.00']);
    expect(tab.getByText('Total assets and Total liabilities and equity differ by 100.00.')).toBeInTheDocument();
    expect(tab.getByText('Result for the year and Profit for the year are equal.')).toBeInTheDocument();
    enter(tab, { 'Retained earnings': '-1,900.00' });
    expect(tab.getByText('Total assets and Total liabilities and equity are equal.')).toBeInTheDocument();
    expect(client.getAnnualReport.mock.calls.length).toBe(reads);
    expect(client.simulate).not.toHaveBeenCalled();
  });

  it('saves the exact amounts and then shows the same totals from the server', async () => {
    const { client, user, tab } = await openTab('Comparatives');
    enter(tab, AR40_TYPED);
    const typed = TOTALS.map((label) => total(tab, label));
    expect(typed).toEqual(['900.00', '700.00', '900.00', '100.00']);

    await user.click(tab.getByRole('button', { name: 'Save comparatives' }));

    await waitFor(() => expect(client.simulate).toHaveBeenCalledTimes(1));
    const [name, payload] = client.simulate.mock.calls[0]!;
    expect(name).toBe('annual-report.set-comparatives');
    expect(payload).toMatchObject({ commandId: expect.stringMatching(UUID), definition: 'T-AR', fiscalYearStart: '2026-01-01', priorStart: '2025-01-01' });
    const sent = (payload as unknown as { amounts: { line: string; amount: string }[] }).amounts.filter((a) => Number(a.amount) !== 0);
    expect(sent.map((a) => [a.line, Number(a.amount)])).toEqual([
      ['CASH', 900],
      ['PAYABLES', 200],
      ['CAPITAL', 2500],
      ['RETAINED', -1900],
      ['RESULT', 100],
      ['REVENUE', 1000],
      ['MATERIALS', -900],
    ]);
    // The spec asks for a dialog only for the mapping; one here is allowed.
    const dialog = screen.queryByRole('dialog');
    if (dialog) await user.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    expect(client.execute.mock.calls[0]![1]).toEqual(payload);
    await user.click(screen.getByRole('tab', { name: 'Statements' }));

    const balanceSheet = await statement();
    await waitFor(() => expect(rowTexts(rowOf(balanceSheet, 'Total assets'))[2]).toBe(typed[0]));
    expect(rowTexts(rowOf(balanceSheet, 'Total equity'))[2]).toBe(typed[1]);
    expect(rowTexts(rowOf(balanceSheet, 'Total liabilities and equity'))[2]).toBe(typed[2]);
    expect(rowTexts(rowOf(await statement('Income statement'), 'Profit for the year'))[2]).toBe(typed[3]);
  });

  it('starts from the entered figures and keeps their prior year start', async () => {
    const world = arGivens();
    world.comparatives = { priorStart: '2025-07-01', amounts: AR40 };
    const { client, user, tab } = await openTab('Comparatives', world);

    expect(input(tab, 'Cash')).toHaveValue('900.00');
    expect(input(tab, 'Retained earnings')).toHaveValue('-1,900.00');
    enter(tab, { Cash: '901.00' });
    await user.click(tab.getByRole('button', { name: 'Save comparatives' }));

    await waitFor(() => expect(client.simulate).toHaveBeenCalled());
    expect(client.simulate.mock.calls[0]![1]).toMatchObject({ priorStart: '2025-07-01' });
  });
});
