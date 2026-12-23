import { screen, waitFor, within } from '@testing-library/react';
import { AnnualReportRequestError } from '../api/annualReports';
import type { AuthUser } from '../auth/auth';
import type { Locale } from '../contracts/types';
import { MESSAGES } from '../i18n/messages';
import type { Session } from '../shell/session';
import { AR_ON, arGivens, arNextFiling, arUnmapped, type ArWorld } from '../test/annualReportFixtures';
import { annualReportClient, FILER_SCOPES, renderAnnualReport, sessionWith } from '../test/annualReportPages';
import { UNAVAILABLE, unavailableServer } from '../test/unavailableServer';
import { userWith } from '../test/vatReturnPages';

// #959: a read that fails takes nothing off the page. Choices and figures that are not saved stay, and the reason has
// *Try again* beside it, for the mapping, the report and the list of years.

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('../shell/session', () => ({ useSession: () => session.value }));

const LOCALES = [['en'], ['et']] as const;
const server = unavailableServer();

function given(world: ArWorld) {
  const client = annualReportClient(world);
  auth.user = userWith(FILER_SCOPES);
  session.value = sessionWith(client);
  return client;
}

type Client = ReturnType<typeof given>;
type User = ReturnType<typeof renderAnnualReport>['user'];

const down = {
  list: (client: Client) => client.listAnnualReports.mockImplementationOnce((...args) => server.listAnnualReports(...args)),
  report: (client: Client) => client.getAnnualReport.mockImplementationOnce((...args) => server.getAnnualReport(...args)),
  mapping: (client: Client) => client.getAnnualReportMapping.mockImplementationOnce((...args) => server.getAnnualReportMapping(...args)),
};

const tabName = (locale: Locale, tab: 'mapping' | 'comparatives' | 'statements') => MESSAGES[locale][`annualReport.tab.${tab}`];
const picker = () => screen.findByRole('combobox', { name: /1700/ });
const reason = (locale: Locale) => screen.findByText(UNAVAILABLE[locale]);
const tryAgain = (locale: Locale) => screen.getByRole('button', { name: MESSAGES[locale]['app.retry'] });

/** Chooses a line for account 1700, saves it, gets no answer and leaves the dialog: the page reads both again. */
async function leaveUnanswered(client: Client, user: User, locale: Locale) {
  const t = MESSAGES[locale];
  client.execute.mockRejectedValueOnce(new Error('network'));
  await user.click(await screen.findByRole('tab', { name: tabName(locale, 'mapping') }));
  await user.selectOptions(await picker(), 'RECEIVABLES');
  await user.click(screen.getByRole('button', { name: t['annualReport.mapping.save'] }));
  const dialog = await screen.findByRole('dialog', { name: t['annualReport.mapping.title'] });
  await user.click(within(dialog).getByRole('button', { name: t['annualReport.mapping.confirm'] }));
  await within(dialog).findByText(t['form.requestFailed']);
  return () => user.click(within(dialog).getByRole('button', { name: t['annualReport.cancel'] }));
}

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(new Date('2027-03-15T10:00:00Z'));
});

afterEach(() => vi.useRealTimers());

describe.each(LOCALES)('a failed read after a save without an answer (%s)', (locale) => {
  it('of the mapping keeps the choices, and Try again reads it', async () => {
    const client = given(arUnmapped());
    const { user } = renderAnnualReport(locale);
    const leave = await leaveUnanswered(client, user, locale);
    down.mapping(client);

    await leave();

    expect(await reason(locale)).toBeInTheDocument();
    expect(await picker()).toHaveValue('RECEIVABLES');
    expect(screen.getByText(new RegExp(MESSAGES[locale]['annualReport.mapping.kept']))).toBeInTheDocument();
    expect(await picker()).toBeDisabled();
    expect(await picker()).toHaveAccessibleDescription(new RegExp(MESSAGES[locale]['annualReport.mapping.stale']));
    expect(screen.getByRole('button', { name: MESSAGES[locale]['annualReport.mapping.save'] })).toBeDisabled();
    expect(tryAgain(locale)).toHaveAccessibleDescription(UNAVAILABLE[locale]);
    await user.click(tryAgain(locale));
    await waitFor(() => expect(screen.queryByText(UNAVAILABLE[locale])).not.toBeInTheDocument());
    expect(screen.queryByRole('button', { name: MESSAGES[locale]['app.retry'] })).not.toBeInTheDocument();
    expect(await picker()).toHaveValue('RECEIVABLES');
    expect(await picker()).toBeEnabled();
    expect(screen.getByRole('button', { name: MESSAGES[locale]['annualReport.mapping.save'] })).toBeEnabled();
    expect(screen.getByRole('tabpanel')).toHaveFocus();
  });

  it('of the report keeps the choices, and Try again reads it', async () => {
    const client = given(arUnmapped());
    const { user } = renderAnnualReport(locale);
    const leave = await leaveUnanswered(client, user, locale);
    down.report(client);

    await leave();

    expect(await reason(locale)).toBeInTheDocument();
    expect(screen.getByText(MESSAGES[locale]['annualReport.stale'])).toBeInTheDocument();
    expect(await picker()).toHaveValue('RECEIVABLES');
    await user.click(tryAgain(locale));
    await waitFor(() => expect(screen.queryByText(UNAVAILABLE[locale])).not.toBeInTheDocument());
    expect(await picker()).toHaveValue('RECEIVABLES');
    expect(screen.getByRole('heading', { level: 1 })).toHaveFocus();
  });
});

describe.each(LOCALES)('a first read that fails (%s)', (locale) => {
  it.each(['list', 'report', 'mapping'] as const)('of the %s has Try again, which shows it', async (read) => {
    const client = given(arGivens());
    down[read](client);
    const { user } = renderAnnualReport(locale);
    if (read === 'mapping') await user.click(await screen.findByRole('tab', { name: tabName(locale, 'mapping') }));
    await reason(locale);

    await user.click(tryAgain(locale));

    expect(await screen.findAllByRole('table')).not.toHaveLength(0);
    expect(screen.queryByText(UNAVAILABLE[locale])).not.toBeInTheDocument();
  });
});

it('both reads fail after a save without an answer: each has its reason, and the choices stay', async () => {
  const client = given(arUnmapped());
  const { user } = renderAnnualReport();
  const leave = await leaveUnanswered(client, user, 'en');
  down.mapping(client);
  down.report(client);

  await leave();

  await waitFor(() => expect(screen.getAllByText(UNAVAILABLE.en)).toHaveLength(2));
  expect(await picker()).toHaveValue('RECEIVABLES');
});

it('Try again says that it reads, keeps the focus, sends one read, and gives the reason again when it fails again', async () => {
  const client = given(arGivens());
  down.report(client);
  const { user } = renderAnnualReport();
  await reason('en');
  let fail = (_error: Error) => {};
  client.getAnnualReport.mockImplementationOnce(() => new Promise((_resolve, reject) => (fail = reject)));
  const reads = client.getAnnualReport.mock.calls.length;

  await user.click(tryAgain('en'));
  await user.click(tryAgain('en'));

  expect(client.getAnnualReport.mock.calls.length).toBe(reads + 1);
  expect(tryAgain('en')).toHaveFocus();
  expect(screen.getByRole('alert')).toHaveTextContent(MESSAGES.en['app.loading']);
  fail(new Error('network'));
  await waitFor(() => expect(screen.getByRole('alert')).toHaveTextContent('Could not load the annual report.'));
  expect(tryAgain('en')).toHaveFocus();
});

it('after a save that cannot be read again the old line cannot be chosen; after Try again it can, and is saved', async () => {
  const world = arUnmapped();
  world.mapping = { '1700': 'CASH' };
  const client = given(world);
  const { user } = renderAnnualReport();
  await user.click(await screen.findByRole('tab', { name: 'Mapping' }));
  const save = async () => {
    await user.click(screen.getByRole('button', { name: 'Save mapping' }));
    const dialog = await screen.findByRole('dialog', { name: 'Save this mapping?' });
    return () => user.click(within(dialog).getByRole('button', { name: 'Save' }));
  };
  await user.selectOptions(await picker(), 'RECEIVABLES');
  const confirm = await save();
  down.mapping(client);
  await confirm();
  await reason('en');
  expect(world.mapping).toMatchObject({ '1700': 'RECEIVABLES' });
  expect(screen.getByText('The mapping is saved.')).toBeInTheDocument();
  expect(screen.queryByText(/unsaved choices/)).not.toBeInTheDocument();

  expect(await picker()).toBeDisabled();
  expect(await picker()).toHaveValue('RECEIVABLES');
  expect(screen.getByRole('button', { name: 'Save mapping' })).toBeDisabled();

  await user.click(tryAgain('en'));
  await waitFor(async () => expect(await picker()).toBeEnabled());
  await user.selectOptions(await picker(), 'CASH');
  await (await save())();
  await waitFor(() => expect(world.mapping).toMatchObject({ '1700': 'CASH' }));
  expect(client.execute).toHaveBeenCalledTimes(2);
});

const refusal = (status: number, code: string) => new AnnualReportRequestError('refused', status, [{ code, message: 'The text of the server.', args: { start: '2026-01-01' } }]);
const FORBIDDEN = 'You do not have permission to read annual reports.';

describe('a loaded page whose next read is refused', () => {
  it('a 404 of the report gives the reason and keeps the page', async () => {
    const client = given(arUnmapped());
    const { user } = renderAnnualReport();
    const leave = await leaveUnanswered(client, user, 'en');
    client.getAnnualReport.mockRejectedValueOnce(refusal(404, 'annual-report.fiscal-year-not-found'));

    await leave();

    expect(await screen.findByText(/^No fiscal year starts on 2026-01-01\./)).toBeInTheDocument();
    expect(await picker()).toHaveValue('RECEIVABLES');
  });

  it('a 403 of the report takes the page down, and the focus of Try again goes to the heading', async () => {
    const client = given(arUnmapped());
    const { user } = renderAnnualReport();
    const leave = await leaveUnanswered(client, user, 'en');
    down.report(client);
    await leave();
    await reason('en');
    client.getAnnualReport.mockRejectedValueOnce(refusal(403, 'auth.missing-scope'));

    await user.click(tryAgain('en'));

    await waitFor(() => expect(screen.getByRole('alert')).toHaveTextContent(FORBIDDEN));
    expect(screen.queryByRole('tab')).not.toBeInTheDocument();
    expect(screen.getByRole('heading', { level: 1 })).toHaveFocus();
  });

  it('a 403 of the mapping takes down only its tab', async () => {
    const client = given(arUnmapped());
    const { user } = renderAnnualReport();
    const leave = await leaveUnanswered(client, user, 'en');
    down.mapping(client);
    await leave();
    await reason('en');
    client.getAnnualReportMapping.mockRejectedValueOnce(refusal(403, 'auth.missing-scope'));

    await user.click(tryAgain('en'));

    const tab = screen.getByRole('tabpanel', { name: 'Mapping' });
    await waitFor(() => expect(within(tab).getByRole('alert')).toHaveTextContent(FORBIDDEN));
    expect(within(tab).queryByRole('table')).not.toBeInTheDocument();
    expect(tab).toHaveFocus();
    await user.click(screen.getByRole('tab', { name: 'Statements' }));
    expect(screen.getByRole('table', { name: 'Balance sheet' })).toBeInTheDocument();
  });
});

it('figures typed for the prior year survive a failed read of the report', async () => {
  const client = given(arUnmapped());
  const { user } = renderAnnualReport();
  await user.click(await screen.findByRole('tab', { name: 'Comparatives' }));
  const [figure] = within(screen.getByRole('tabpanel', { name: 'Comparatives' })).getAllByRole<HTMLInputElement>('textbox', { name: /Cash|Bank/i });
  await user.type(figure!, '12');
  const leave = await leaveUnanswered(client, user, 'en');
  down.report(client);

  await leave();

  await reason('en');
  await user.click(screen.getByRole('tab', { name: 'Comparatives' }));
  expect(figure).toBeInTheDocument();
  expect(figure!.value).toMatch(/^12/);
});

it('no filing is recorded on a list of filings that could not be read again', async () => {
  const world = arGivens();
  const client = given(world);
  const { user } = renderAnnualReport();
  await user.click(await screen.findByRole('button', { name: 'Record filing' }));
  const dialog = await screen.findByRole('dialog', { name: 'Record the filing?' });
  await user.click(within(dialog).getByRole('checkbox'));
  client.execute.mockImplementationOnce(async () => {
    world.filings.push(arNextFiling(world, AR_ON)!); // recorded, but the answer is lost
    throw new Error('network');
  });
  await user.click(within(dialog).getByRole('button', { name: MESSAGES.en['annualReport.filing.confirm'] }));
  await within(dialog).findByText(MESSAGES.en['form.requestFailed']);
  down.list(client);

  await user.click(within(dialog).getByRole('button', { name: 'Cancel' }));

  await reason('en');
  const record = screen.getByRole('button', { name: 'Record filing' });
  expect(record).toBeDisabled();
  expect(record).toHaveAccessibleDescription('A filing can be recorded once the report has been read again.');
  await user.click(tryAgain('en'));
  await waitFor(() => expect(record).toBeEnabled());
  expect(screen.getByRole('table', { name: MESSAGES.en['annualReport.filings'] })).toBeInTheDocument();
});
