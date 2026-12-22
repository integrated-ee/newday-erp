import { screen, waitFor, within } from '@testing-library/react';
import type { AuthUser } from '../auth/auth';
import type { Session } from '../shell/session';
import { AR40, arGivens, arUnmapped, type ArWorld } from '../test/annualReportFixtures';
import { annualReportClient, FILER_SCOPES, NOT_DOWNLOADED, renderAnnualReport, sessionWith } from '../test/annualReportPages';
import { captureDownloads, userWith } from '../test/vatReturnPages';

// docs/specs/annual-report.md, errata of 22 Dec 2026 (#89): what the page says beside the figures.

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('../shell/session', () => ({ useSession: () => session.value }));

function given(world: ArWorld) {
  const client = annualReportClient(world);
  auth.user = userWith(FILER_SCOPES);
  session.value = sessionWith(client);
  return client;
}

const REPLACES = /Figures saved here replace the whole column/;

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(new Date('2027-03-15T10:00:00Z'));
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.useRealTimers();
});

it.each([
  ['en', /^Check Total assets = Total liabilities and equity fails in the current year: /],
  ['et', /^Kontroll Varad kokku = .+ ei klapi aruandeaastal: /],
] as const)('names a failed check by the two lines it compares (%s)', async (locale, text) => {
  const world = arGivens();
  world.accounts[0]!.net += 10_000;
  given(world);
  renderAnnualReport(locale);

  expect(await screen.findByText(text)).toBeInTheDocument();
});

it('says that saved comparatives replace the whole column only while the books give it', async () => {
  const world = arGivens();
  const client = given(world);
  const read = client.getAnnualReport.getMockImplementation()!;
  client.getAnnualReport.mockImplementation(async (...args) => {
    const preview = await read(...args);
    return world.comparatives ? preview : { ...preview, priorYear: { start: '2025-01-01', end: '2025-12-31', source: 'books' } };
  });
  const { user, unmount } = renderAnnualReport();
  await user.click(await screen.findByRole('tab', { name: 'Comparatives' }));
  expect(screen.getByText(REPLACES)).toBeInTheDocument();
  unmount();

  world.comparatives = { priorStart: '2025-01-01', amounts: AR40 };
  const again = renderAnnualReport();
  await again.user.click(await screen.findByRole('tab', { name: 'Comparatives' }));
  expect(screen.queryByText(REPLACES)).not.toBeInTheDocument();
});

it('shows no prior column in the mapping when the books have no prior year', async () => {
  const world = arGivens();
  world.comparatives = { priorStart: '2025-01-01', amounts: AR40 };
  const client = given(world);
  const read = client.listAnnualReports.getMockImplementation()!;
  client.listAnnualReports.mockImplementation(async (...args) => {
    const list = await read(...args);
    return { ...list, fiscalYears: list.fiscalYears.filter((y) => y.start !== '2025-01-01') };
  });
  const { user } = renderAnnualReport();
  await user.click(await screen.findByRole('tab', { name: 'Mapping' }));

  const table = within(screen.getByRole('tabpanel', { name: 'Mapping' })).findByRole('table');

  expect(within(await table).getAllByRole('columnheader')).toHaveLength(4);
});

it('keeps a choice the server did not save when the dialog is left without an answer', async () => {
  const client = given(arUnmapped());
  client.execute.mockRejectedValueOnce(new Error('network'));
  const { user } = renderAnnualReport();
  await user.click(await screen.findByRole('tab', { name: 'Mapping' }));
  await user.selectOptions(await screen.findByRole('combobox', { name: 'Line of account 1700' }), 'RECEIVABLES');
  await user.click(screen.getByRole('button', { name: 'Save mapping' }));
  const dialog = await screen.findByRole('dialog', { name: 'Save this mapping?' });
  await user.click(within(dialog).getByRole('button', { name: 'Save' }));
  await within(dialog).findByText(/Sending again is safe/);
  const reads = client.getAnnualReportMapping.mock.results.length;

  await user.click(within(dialog).getByRole('button', { name: 'Cancel' }));

  await waitFor(() => expect(client.getAnnualReportMapping.mock.results.length).toBe(reads + 1));
  await client.getAnnualReportMapping.mock.results.at(-1)!.value;
  await waitFor(() => expect(screen.getByRole('button', { name: 'Save mapping' })).toBeEnabled());
  expect(screen.getByRole('combobox', { name: 'Line of account 1700' })).toHaveValue('RECEIVABLES');
});

it('a browser that cannot hash still saves the file, and the dialog warns', async () => {
  given(arGivens());
  vi.stubGlobal('crypto', { getRandomValues: crypto.getRandomValues.bind(crypto), randomUUID: crypto.randomUUID.bind(crypto) });
  const { user } = renderAnnualReport();
  const button = await screen.findByRole('button', { name: 'Download' });
  const downloads = captureDownloads();
  try {
    await user.click(button);
    await waitFor(() => expect(downloads.saved).toHaveLength(1));
  } finally {
    downloads.restore();
  }

  await user.click(screen.getByRole('button', { name: 'Record filing' }));

  expect(within(await screen.findByRole('dialog', { name: 'Record the filing?' })).getByText(NOT_DOWNLOADED)).toBeInTheDocument();
});
