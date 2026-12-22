import { screen, waitFor, within } from '@testing-library/react';
import { AnnualReportRequestError } from '../api/annualReports';
import type { AuthUser } from '../auth/auth';
import { en, et } from '../i18n/messages';
import type { Session } from '../shell/session';
import { AR40, AR_FILE_NAME, AR_ON, arFile, arGivens, arLatePosting, arNextFiling, arUnmapped, type ArWorld } from '../test/annualReportFixtures';
import { annualReportClient, FILER_SCOPES, NOT_DOWNLOADED, renderAnnualReport, sessionWith, UPLOADED } from '../test/annualReportPages';
import { deferred, result, UUID } from '../test/fixtures';
import { UNAVAILABLE, unavailableServer } from '../test/unavailableServer';
import { blobText, captureDownloads, rowOf, rowTexts, userWith } from '../test/vatReturnPages';
import { APP_PAGES } from '../views/viewDefinition';

// docs/specs/annual-report.md section 7, AR60-AR62, AR65, AR72 and AR73 (#89): the Annual report page over a fake client
// that answers T-AR's numbers. The Mapping and Comparatives tabs are in AnnualReportTabs.test.tsx.

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('../shell/session', () => ({ useSession: () => session.value }));

const NBSP = String.fromCharCode(0xa0);

function given(world: ArWorld = arGivens(), options: { scopes?: readonly string[]; definitions?: { code: string; en: string; et: string }[] } = {}) {
  const scopes = options.scopes ?? FILER_SCOPES;
  const client = annualReportClient(world, options.definitions);
  auth.user = userWith(scopes);
  session.value = sessionWith(client, scopes);
  return client;
}

/** A world whose current file is already filed as filing 1. */
function filed(): ArWorld {
  const world = arGivens();
  world.filings.push(arNextFiling(world, AR_ON)!);
  return world;
}

const statement = (name = 'Balance sheet') => screen.findByRole('table', { name });

type User = ReturnType<typeof renderAnnualReport>['user'];

/** Downloads first: the spec offers the filing after the download. */
async function downloadThenRecord(user: User) {
  const downloads = captureDownloads();
  try {
    await user.click(screen.getByRole('button', { name: 'Download' }));
    await waitFor(() => expect(downloads.saved).toHaveLength(1));
    await user.click(screen.getByRole('button', { name: 'Record filing' }));
  } finally {
    downloads.restore();
  }
}

const recordDialog = () => screen.findByRole('dialog', { name: 'Record the filing?' });

const uploadedBox = (dialog: HTMLElement) => within(dialog).getByRole('checkbox', { name: UPLOADED });

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(new Date('2027-03-15T10:00:00Z'));
});

afterEach(() => vi.useRealTimers());

describe('AR60 the statements', () => {
  it('has an address for the page view', () => {
    expect(APP_PAGES['annual-report']).toBe('/annual-report');
  });

  it('opens the newest ended year for the company today and shows both statements in line order', async () => {
    const client = given();
    renderAnnualReport();

    const balanceSheet = await statement();
    const income = await statement('Income statement');

    expect(screen.getByRole('heading', { level: 1, name: 'Annual report' })).toBeInTheDocument();
    expect(client.getAnnualReport.mock.calls.map((c) => c.slice(0, 4))).toEqual([['T-AR', '2026-01-01', AR_ON, 'demo']]);
    const rows = (table: HTMLElement) => [...table.querySelectorAll('tbody tr')].map((row) => rowTexts(row as HTMLTableRowElement).slice(0, 2));
    expect(rows(balanceSheet)).toEqual([
      ['Cash', '2,940.00'],
      ['Receivables', '620.00'],
      ['Total assets', '3,560.00'],
      ['Payables', '660.00'],
      ['Share capital', '2,500.00'],
      ['Retained earnings', '0.00'],
      ['Result for the year', '400.00'],
      ['Total equity', '2,900.00'],
      ['Total liabilities and equity', '3,560.00'],
    ]);
    expect(rows(income)).toEqual([
      ['Revenue', '1,500.00'],
      ['Other income', '0.00'],
      ['Materials', '-300.00'],
      ['Staff costs', '-800.00'],
      ['Profit for the year', '400.00'],
    ]);
  });

  it('shows the current column before the prior one', async () => {
    const world = arGivens();
    world.comparatives = { priorStart: '2025-01-01', amounts: AR40 };
    given(world);
    renderAnnualReport();

    const balanceSheet = await statement();

    expect(rowTexts(rowOf(balanceSheet, 'Total assets'))).toEqual(['Total assets', '3,560.00', '900.00']);
    expect(rowTexts(rowOf(balanceSheet, 'Retained earnings'))).toEqual(['Retained earnings', '0.00', '-1,900.00']);
    const headers = within(balanceSheet)
      .getAllByRole('columnheader')
      .map((h) => h.textContent ?? '');
    const current = headers.findIndex((h) => h.includes('2026'));
    expect(current).toBeGreaterThanOrEqual(0);
    expect(headers.findIndex((h) => h.includes('2025'))).toBeGreaterThan(current);
  });

  it('offers the fiscal years, the ended ones newest first, and reads the one chosen', async () => {
    const client = given();
    const { user } = renderAnnualReport();
    await statement();
    const picker = screen.getByRole<HTMLSelectElement>('combobox', { name: 'Fiscal year' });

    expect(picker).toHaveValue('2026-01-01');
    const values = [...picker.options].map((o) => o.value).filter((v) => v !== '');
    expect(values).toContain('2027-01-01');
    expect(values.filter((v) => v !== '2027-01-01')).toEqual(['2026-01-01', '2025-01-01']);
    await user.selectOptions(picker, '2025-01-01');

    await waitFor(() => expect(client.getAnnualReport.mock.calls.at(-1)!.slice(0, 3)).toEqual(['T-AR', '2025-01-01', AR_ON]));
  });

  it('asks for the definition only when the company has several', async () => {
    given();
    const { unmount } = renderAnnualReport();
    await statement();
    expect(screen.queryByRole('combobox', { name: 'Report form' })).not.toBeInTheDocument();
    unmount();

    const client = given(arGivens(), { definitions: [{ code: 'T-OTHER', en: 'Other report', et: 'Teine aruanne' }] });
    const { user } = renderAnnualReport();
    await statement();
    await user.selectOptions(screen.getByRole('combobox', { name: 'Report form' }), 'Other report');

    await waitFor(() => expect(client.getAnnualReport.mock.calls.at(-1)![0]).toBe('T-OTHER'));
  });

  it('shows the warnings and the errors above the statements, which stay visible', async () => {
    given(arUnmapped());
    renderAnnualReport();
    const table = await statement();

    const error = screen.getByText(/Account 1700 Equipment has 100\.00 in the current year but feeds no line/);
    const warning = screen.getByText(/The report has no comparatives for the prior year/);

    for (const text of [error, warning]) {
      expect(text.compareDocumentPosition(table) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    }
    expect(rowTexts(rowOf(table, 'Cash')).slice(0, 2)).toEqual(['Cash', '2,840.00']);
  });

  it("an unmapped account's button opens the mapping at that account", async () => {
    // Two unmapped accounts: the second's button must not open the first.
    const world = arUnmapped();
    world.accounts.splice(3, 0, { no: '1800', name: 'Software', category: 'asset', net: 4000, defaultLine: null });
    given(world);
    const { user } = renderAnnualReport();
    await statement();
    const item = screen.getByText(/Account 1800 Software has 40\.00/).closest('li')!;

    await user.click(within(item).getByRole('button'));

    expect(await screen.findByRole('tab', { name: 'Mapping' })).toHaveAttribute('aria-selected', 'true');
    await waitFor(() => expect(screen.getByRole('combobox', { name: 'Line of account 1800' })).toHaveFocus());
    expect(screen.queryByText('Command page')).not.toBeInTheDocument();
  });

  it('a person without reporting.read sees why and asks nothing', async () => {
    const client = given(arGivens(), { scopes: ['sales.post'] });
    renderAnnualReport();

    expect(await screen.findByText('You do not have permission to read annual reports.')).toBeInTheDocument();
    expect(client.listAnnualReports).not.toHaveBeenCalled();
  });

  it('a failed read says so', async () => {
    const client = given();
    client.getAnnualReport.mockRejectedValue(new Error('network'));
    renderAnnualReport();

    expect(await screen.findByText('Could not load the annual report.')).toBeInTheDocument();
  });
});

describe('AR61 explain', () => {
  it('explains an amount with each of its own queries, sent back unchanged, and their sum', async () => {
    const client = given();
    const { user } = renderAnnualReport();
    const table = await statement();

    await user.click(within(table).getByRole('button', { name: /^Explain Payables\b.*660\.00/ }));

    const dialog = await screen.findByRole('dialog', { name: /Payables/ });
    await waitFor(() => expect(client.explainReportCell).toHaveBeenCalledTimes(2));
    const queries = client.explainReportCell.mock.calls.map((c) => c[0]);
    expect(queries.map((q) => [q.accounts, q.from, q.to, q.flipSign, q.closingEntries])).toEqual([
      [['2100', '2410'], null, '2025-12-31', true, 'include'],
      [['2100', '2410'], '2026-01-01', '2026-12-31', true, 'exclude'],
    ]);
    await waitFor(() => expect(dialog).toHaveTextContent(/660\.00/));
    expect(dialog).toHaveTextContent(/300\.00/);
    expect(dialog).toHaveTextContent(/360\.00/);
  });

  it('explains a total by the lines it adds up, without a request', async () => {
    const client = given();
    const { user } = renderAnnualReport();
    const table = await statement();

    await user.click(within(table).getByRole('button', { name: /^Explain Total assets\b.*3,560\.00/ }));

    const dialog = await screen.findByRole('dialog', { name: /Total assets/ });
    expect(dialog).toHaveTextContent(/Cash.*2,940\.00/);
    expect(dialog).toHaveTextContent(/Receivables.*620\.00/);
    expect(client.explainReportCell).not.toHaveBeenCalled();
  });
});

describe('AR62 the download', () => {
  it('saves the file of the download route under the name the server gave', async () => {
    const world = arGivens();
    const client = given(world);
    const downloads = captureDownloads();
    try {
      const { user } = renderAnnualReport();
      await statement();

      await user.click(screen.getByRole('button', { name: 'Download' }));

      await waitFor(() => expect(downloads.saved).toHaveLength(1));
      expect(client.download.mock.calls).toEqual([['/annual-reports/T-AR/2026-01-01/file?on=2027-03-15', 'demo']]);
      expect(downloads.saved[0]!.name).toBe(AR_FILE_NAME);
      expect(await blobText(downloads.saved[0]!.blob)).toBe(arFile(world)!.content);
    } finally {
      downloads.restore();
    }
  });

  it('is disabled with the reason while the report has errors', async () => {
    const client = given(arUnmapped());
    const { user } = renderAnnualReport();
    await statement();

    const button = screen.getByRole('button', { name: 'Download' });

    expect(button).toBeDisabled();
    expect(button).toHaveAccessibleDescription('The file can be downloaded once the report has no errors.');
    await user.click(button);
    expect(client.download).not.toHaveBeenCalled();
  });
});

describe('AR65 recording the filing', () => {
  it("simulates with the preview's date and hash, shows the file and its hash, then commits the same command", async () => {
    const world = arGivens();
    const file = arFile(world)!;
    const client = given(world);
    const { user } = renderAnnualReport();
    await statement();

    await downloadThenRecord(user);

    const dialog = await screen.findByRole('dialog', { name: 'Record the filing?' });
    expect(within(dialog).getByText(AR_FILE_NAME)).toBeInTheDocument();
    expect(within(dialog).getByText(file.sha256)).toBeInTheDocument();
    expect(client.simulate.mock.calls.map((c) => c.slice(0, 3))).toEqual([
      ['annual-report.record-filing', { commandId: expect.stringMatching(UUID), definition: 'T-AR', fiscalYearStart: '2026-01-01', on: AR_ON, expectedHash: file.sha256 }, 'demo'],
    ]);
    expect(client.execute).not.toHaveBeenCalled();
    await user.click(uploadedBox(dialog));
    await user.click(within(dialog).getByRole('button', { name: 'Record' }));

    expect(await screen.findByText('Filing 1 is recorded.')).toBeInTheDocument();
    expect(client.execute.mock.calls.map((c) => c.slice(0, 3))).toEqual([client.simulate.mock.calls[0]!.slice(0, 3)]);
    expect(world.filings).toHaveLength(1);
    expect(screen.queryByText(/differs from filing/)).not.toBeInTheDocument();
  });

  it('two clicks on Record send the filing once', async () => {
    const client = given();
    const answer = deferred<ReturnType<typeof result>>();
    client.execute.mockImplementation(() => answer.promise);
    const { user } = renderAnnualReport();
    await statement();
    await downloadThenRecord(user);
    const dialog = await recordDialog();
    await user.click(uploadedBox(dialog));
    const confirm = within(dialog).getByRole('button', { name: 'Record' });

    await user.dblClick(confirm);
    answer.resolve(result({ status: 'committed' }));

    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(client.execute).toHaveBeenCalledTimes(1);
  });

  it('a posting after the preview: the refused simulation is shown and nothing is committed', async () => {
    // AR68 as the page meets it. The books change after the download, before Record filing.
    const world = arGivens();
    const client = given(world);
    const { user } = renderAnnualReport();
    await statement();
    const read = client.download.getMockImplementation()!;
    client.download.mockImplementation(async (...args) => {
      const file = await read(...args);
      arLatePosting(world);
      return file;
    });

    await downloadThenRecord(user);

    expect(await screen.findByText(/file has changed/)).toBeInTheDocument();
    expect(client.execute).not.toHaveBeenCalled();
    expect(world.filings).toHaveLength(0);
  });

  it('cancelling the dialog records nothing', async () => {
    const world = arGivens();
    const client = given(world);
    const { user } = renderAnnualReport();
    await statement();
    await downloadThenRecord(user);

    await user.click(within(await screen.findByRole('dialog', { name: 'Record the filing?' })).getByRole('button', { name: 'Cancel' }));

    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(client.execute).not.toHaveBeenCalled();
  });
});

describe('AR65 the person states what was uploaded', () => {
  /** Opens *Record filing* without waiting for a download. */
  async function openRecord(user: User) {
    await user.click(screen.getByRole('button', { name: 'Record filing' }));
    return recordDialog();
  }

  async function download(user: User) {
    const downloads = captureDownloads();
    try {
      await user.click(screen.getByRole('button', { name: 'Download' }));
      await waitFor(() => expect(downloads.saved).toHaveLength(1));
    } finally {
      downloads.restore();
    }
  }

  const cancel = async (user: User, dialog: HTMLElement) => {
    await user.click(within(dialog).getByRole('button', { name: 'Cancel' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
  };

  it('names the year, the form, the file and its hash, and Record waits for the box', async () => {
    const world = arGivens();
    const { sha256 } = arFile(world)!;
    const client = given(world);
    const { user } = renderAnnualReport();
    await statement();
    await downloadThenRecord(user);

    const dialog = await recordDialog();

    expect(within(dialog).getByText(AR_FILE_NAME)).toBeInTheDocument();
    expect(within(dialog).getByText(sha256)).toBeInTheDocument();
    // The file's name has the year in it too, so it does not count.
    const rest = dialog.textContent!.replace(AR_FILE_NAME, '').replace(sha256, '');
    expect(rest).toMatch(/2026/);
    expect(rest).toMatch(/Test annual report/);
    const record = within(dialog).getByRole('button', { name: 'Record' });
    expect(uploadedBox(dialog)).not.toBeChecked();
    expect(record).toBeDisabled();
    await user.click(record);
    expect(client.execute).not.toHaveBeenCalled();
    await user.click(uploadedBox(dialog));
    expect(record).toBeEnabled();
    await user.click(uploadedBox(dialog));
    expect(record).toBeDisabled();
  });

  it('a file downloaded here gives no warning', async () => {
    given();
    const { user } = renderAnnualReport();
    await statement();
    await downloadThenRecord(user);

    const dialog = await recordDialog();

    expect(uploadedBox(dialog)).toBeInTheDocument();
    await waitFor(() => expect(within(dialog).queryByText(NOT_DOWNLOADED)).not.toBeInTheDocument());
  });

  it('without a download the dialog warns and still records', async () => {
    const world = arGivens();
    const client = given(world);
    const { user } = renderAnnualReport();
    await statement();

    const dialog = await openRecord(user);
    expect(await within(dialog).findByText(NOT_DOWNLOADED)).toBeInTheDocument();
    await user.click(uploadedBox(dialog));
    await user.click(within(dialog).getByRole('button', { name: 'Record' }));

    expect(await screen.findByText('Filing 1 is recorded.')).toBeInTheDocument();
    expect(client.execute).toHaveBeenCalledTimes(1);
  });

  it('a download from before the books changed is another file: it warns until the new one is downloaded', async () => {
    // Downloaded H1; the mapping moves the receivables to cash, so the report's file is H2.
    const world = arGivens();
    const before = arFile(world)!.sha256;
    given(world);
    const { user } = renderAnnualReport();
    await statement();
    await download(user);
    const first = await openRecord(user);
    await user.click(uploadedBox(first));
    await cancel(user, first);
    await user.click(screen.getByRole('tab', { name: 'Mapping' }));
    await user.selectOptions(await screen.findByRole('combobox', { name: 'Line of account 1200' }), 'CASH');
    await user.click(screen.getByRole('button', { name: 'Save mapping' }));
    await user.click(within(await screen.findByRole('dialog', { name: 'Save this mapping?' })).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    await user.click(screen.getByRole('tab', { name: 'Statements' }));
    const table = await statement();
    await waitFor(() => expect(rowTexts(rowOf(table, 'Cash'))[1]).toBe('3,560.00'));

    const stale = await openRecord(user);

    const now = arFile(world)!.sha256;
    expect(now).not.toBe(before);
    expect(within(stale).getByText(now)).toBeInTheDocument();
    expect(await within(stale).findByText(NOT_DOWNLOADED)).toBeInTheDocument();
    // What the person stated about the first file says nothing about this one.
    expect(uploadedBox(stale)).not.toBeChecked();
    await cancel(user, stale);

    await download(user);
    const fresh = await openRecord(user);
    await waitFor(() => expect(within(fresh).queryByText(NOT_DOWNLOADED)).not.toBeInTheDocument());
  });

  it('a downloaded file that is not the one shown: the page says the report has changed, reads it again and does not count it', async () => {
    // The books changed after the page read the report, before the download.
    const world = arGivens();
    const client = given(world);
    const { user } = renderAnnualReport();
    const table = await statement();
    expect(rowTexts(rowOf(table, 'Cash'))[1]).toBe('2,940.00');
    arLatePosting(world);
    const reads = client.getAnnualReport.mock.calls.length;
    const downloads = captureDownloads();
    try {
      await user.click(screen.getByRole('button', { name: 'Download' }));

      expect(await screen.findByText(/report has changed/i)).toBeInTheDocument();
      await waitFor(() => expect(client.getAnnualReport.mock.calls.length).toBe(reads + 1));
      const reread = await statement();
      await waitFor(() => expect(rowTexts(rowOf(reread, 'Cash'))[1]).toBe('2,890.00'));
    } finally {
      downloads.restore();
    }

    expect(await within(await openRecord(user)).findByText(NOT_DOWNLOADED)).toBeInTheDocument();
  });

  it('asks and warns in Estonian', async () => {
    given();
    const { user } = renderAnnualReport('et');
    await statement('Bilanss');
    await user.click(screen.getByRole('button', { name: 'Märgi esitatuks' }));

    const dialog = await screen.findByRole('dialog', { name: 'Kas märkida aruanne esitatuks?' });

    expect(within(dialog).getByRole('checkbox', { name: 'Laadisin selle faili registri portaali üles' })).not.toBeChecked();
    expect(await within(dialog).findByText('Seda faili pole siin alla laaditud. Kontrolli, et üles laaditud failil on sama räsi.')).toBeInTheDocument();
    expect(within(dialog).getByRole('button', { name: 'Märgi esitatuks' })).toBeDisabled();
  });
});

describe('AR72 the file differs from the one filed', () => {
  it('says so when the books changed after the filing, and not before', async () => {
    given(filed());
    const { unmount } = renderAnnualReport();
    await statement();
    expect(screen.queryByText(/differs from filing/)).not.toBeInTheDocument();
    unmount();

    const changed = filed();
    arLatePosting(changed);
    given(changed);
    renderAnnualReport();
    await statement();

    expect(await screen.findByText('The current file differs from filing 1.')).toBeInTheDocument();
  });

  it('compares with the latest filing', async () => {
    const world = filed();
    arLatePosting(world);
    world.filings.push(arNextFiling(world, AR_ON)!);
    given(world);
    const { unmount } = renderAnnualReport();
    await statement();
    expect(screen.queryByText(/differs from filing/)).not.toBeInTheDocument();
    unmount();

    arLatePosting(world);
    given(world);
    renderAnnualReport();

    expect(await screen.findByText('The current file differs from filing 2.')).toBeInTheDocument();
  });
});

describe('AR72 the newest filing is the last one recorded', () => {
  it('compares with filing 2 although filing 1 has the later date', async () => {
    const world = arGivens();
    world.filings.push(arNextFiling(world, '2027-04-01')!);
    arLatePosting(world);
    world.filings.push(arNextFiling(world, '2027-03-20')!);
    given(world);
    const { unmount } = renderAnnualReport();
    await statement();
    expect(await screen.findByRole('table', { name: 'Filings' })).toBeInTheDocument();
    expect(screen.queryByText(/differs from filing/)).not.toBeInTheDocument();
    unmount();

    arLatePosting(world);
    given(world);
    renderAnnualReport();

    expect(await screen.findByText('The current file differs from filing 2.')).toBeInTheDocument();
    expect(screen.queryByText(/differs from filing 1/)).not.toBeInTheDocument();
  });
});

describe('AR72 with two definitions', () => {
  const definitions = [{ code: 'T-OTHER', en: 'Other report', et: 'Teine aruanne' }];
  const otherFilings = [1, 2].map((n) => ({ definition: 'T-OTHER', sha256: `sha256:${String(n).repeat(64)}` }));

  it("another definition's later filing is no reason for the notice", async () => {
    given({ ...filed(), otherFilings }, { definitions });
    renderAnnualReport();
    await statement();

    // The list has arrived (the picker is there) and still nothing differs.
    expect(screen.getByRole('combobox', { name: 'Report form' })).toBeInTheDocument();
    expect(screen.queryByText(/differs from filing/)).not.toBeInTheDocument();
  });

  it("the notice names this definition's latest filing, not the other's", async () => {
    const world: ArWorld = { ...filed(), otherFilings };
    arLatePosting(world);
    given(world, { definitions });
    renderAnnualReport();

    expect(await screen.findByText('The current file differs from filing 1.')).toBeInTheDocument();
    expect(screen.queryByText(/differs from filing 2/)).not.toBeInTheDocument();
  });
});

describe('AR73 in Estonian', () => {
  it('shows the statements, labels, amounts and the notice in Estonian', async () => {
    const world = filed();
    arLatePosting(world);
    given(world);
    renderAnnualReport('et');

    const balanceSheet = await statement('Bilanss');

    expect(screen.getByRole('heading', { level: 1, name: 'Majandusaasta aruanne' })).toBeInTheDocument();
    expect(screen.getByRole('combobox', { name: 'Majandusaasta' })).toHaveValue('2026-01-01');
    expect(rowTexts(rowOf(balanceSheet, 'Raha')).slice(0, 2)).toEqual(['Raha', `2${NBSP}890,00`]);
    expect(screen.getAllByRole('tab').map((t) => t.textContent)).toEqual(['Aruanded', 'Kontode vastavused', 'Võrdlusandmed']);
    expect(screen.getByRole('button', { name: 'Laadi alla' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Märgi esitatuks' })).toBeInTheDocument();
    expect(await screen.findByText('Praegune fail erineb esitamisel nr 1 esitatud failist.')).toBeInTheDocument();
  });

  it('shows an error and the download reason in Estonian', async () => {
    given(arUnmapped());
    renderAnnualReport('et');
    await statement('Bilanss');

    expect(screen.getByText(/Kontol 1700 Equipment on aruandeaastal 100,00, kuid see ei lähe ühelegi reale\./)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Laadi alla' })).toHaveAccessibleDescription('Faili saab alla laadida, kui aruandes pole vigu.');
  });
});

describe('a server that cannot read right now (503 read.not-available, #95)', () => {
  it.each([
    ['the list of years', 'en'],
    ['the list of years', 'et'],
    ['the report', 'en'],
    ['the report', 'et'],
    ['the mapping', 'en'],
    ['the mapping', 'et'],
  ] as const)('%s says so in the UI language (%s)', async (read, locale) => {
    const client = given();
    const server = unavailableServer();
    if (read === 'the list of years') client.listAnnualReports.mockImplementation((...args) => server.listAnnualReports(...args));
    if (read === 'the report') client.getAnnualReport.mockImplementation((...args) => server.getAnnualReport(...args));
    if (read === 'the mapping') client.getAnnualReportMapping.mockImplementation((...args) => server.getAnnualReportMapping(...args));
    const { user } = renderAnnualReport(locale);
    if (read === 'the mapping') await user.click(await screen.findByRole('tab', { name: locale === 'et' ? et['annualReport.tab.mapping'] : en['annualReport.tab.mapping'] }));

    // The page's own errors of an unmapped account may stand above: the reason is one notice of its own.
    await waitFor(() => expect(screen.getAllByRole('alert').map((a) => a.textContent)).toContain(UNAVAILABLE[locale]));
    expect(screen.queryByRole('table')).not.toBeInTheDocument();
  });
});

describe('a refused read of the mapping', () => {
  it.each([
    [404, 'annual-report.fiscal-year-not-found', 'No fiscal year starts on 2026-01-01. Choose the first day of a fiscal year, or open the fiscal year.'],
    [403, 'auth.missing-scope', 'You do not have permission to read annual reports.'],
  ] as const)('a %i shows its reason on the Mapping tab (%s)', async (status, code, text) => {
    const client = given();
    client.getAnnualReportMapping.mockRejectedValue(
      new AnnualReportRequestError('refused', status, [{ code, message: 'The text of the server.', field: null, rule: null, suggestion: null, args: { start: '2026-01-01' } }]),
    );
    const { user } = renderAnnualReport();
    await user.click(await screen.findByRole('tab', { name: en['annualReport.tab.mapping'] }));

    await waitFor(() => expect(within(screen.getByRole('tabpanel')).getByRole('alert')).toHaveTextContent(text));
    expect(screen.queryByRole('table')).not.toBeInTheDocument();
  });
});
