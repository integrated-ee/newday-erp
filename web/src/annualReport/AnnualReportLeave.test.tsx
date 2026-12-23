import { act, fireEvent, screen, waitFor, within } from '@testing-library/react';
import type { AnnualReportsClient } from '../api/annualReports';
import type { AuthUser } from '../auth/auth';
import type { Locale } from '../contracts/types';
import { MESSAGES } from '../i18n/messages';
import { AskFirstContext } from '../shell/LeaveGuard';
import type { Session } from '../shell/session';
import { arGivens, arUnmapped, type ArWorld } from '../test/annualReportFixtures';
import { annualReportClient, FILER_SCOPES, renderAnnualReport, sessionWith } from '../test/annualReportPages';
import { refused, result } from '../test/fixtures';
import { userWith } from '../test/vatReturnPages';

// #988: lines chosen in Mapping and figures typed in Comparatives that are not saved are not lost without a question.

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('../shell/session', () => ({ useSession: () => session.value }));

const TEXTS = {
  en: { title: 'Leave without saving?', message: 'What you changed has not been saved and will be lost.' },
  et: { title: 'Lahkuda salvestamata?', message: 'Muudatused ei ole salvestatud ja lähevad kaotsi.' },
} as const;

type ArList = Awaited<ReturnType<AnnualReportsClient['listAnnualReports']>>;

function open(locale: Locale = 'en', world: ArWorld = arUnmapped()) {
  const client = annualReportClient(world, [{ code: 'T-B', en: 'Second report', et: 'Teine aruanne' }]);
  auth.user = userWith(FILER_SCOPES);
  session.value = sessionWith(client);
  return { client, ...renderAnnualReport(locale) };
}

type Page = ReturnType<typeof open>;

const tabName = (locale: Locale, tab: 'mapping' | 'comparatives') => MESSAGES[locale][`annualReport.tab.${tab}`];
const picker = () => screen.findByRole('combobox', { name: /1700/ });
const cash = (locale: Locale = 'en') => within(screen.getByRole('tabpanel', { name: tabName(locale, 'comparatives') })).getByRole('textbox', { name: locale === 'en' ? 'Cash' : 'Raha' });

/** Unsaved work in each tab, and what shows that it is still there. */
const WORK = {
  mapping: {
    async change({ user }: Page, locale: Locale = 'en') {
      await user.click(await screen.findByRole('tab', { name: tabName(locale, 'mapping') }));
      await user.selectOptions(await picker(), 'RECEIVABLES');
    },
    kept: async (_locale: Locale = 'en') => expect(await picker()).toHaveValue('RECEIVABLES'),
    gone: async () => expect(await picker()).not.toHaveValue('RECEIVABLES'),
  },
  comparatives: {
    async change({ user }: Page, locale: Locale = 'en') {
      await user.click(await screen.findByRole('tab', { name: tabName(locale, 'comparatives') }));
      await user.type(cash(locale), '900');
    },
    kept: async (locale: Locale = 'en') => expect((cash(locale) as HTMLInputElement).value).toMatch(/^900/),
    gone: async () => expect(await waitFor(() => cash())).toHaveValue(''),
  },
};
const BOTH = [['mapping'], ['comparatives']] as const;

/** Ways off the work, and what shows that the person got there. */
const WAYS = {
  'a link': { go: ({ router }: Page) => act(() => router.navigate('/commands/some.command')), arrived: () => screen.findByText('Command page') },
  Back: { go: ({ router }: Page) => act(() => router.navigate(-1)), arrived: () => screen.findByText('Elsewhere page') },
  'another fiscal year': {
    go: ({ user }: Page) => user.selectOptions(screen.getByRole('combobox', { name: 'Fiscal year' }), '2025-01-01'),
    arrived: () => waitFor(() => expect(screen.getByRole('combobox', { name: 'Fiscal year' })).toHaveValue('2025-01-01')),
  },
  'another report form': {
    go: ({ user }: Page) => user.selectOptions(screen.getByRole('combobox', { name: 'Report form' }), 'T-B'),
    arrived: () => waitFor(() => expect(screen.getByRole('combobox', { name: 'Report form' })).toHaveValue('T-B')),
  },
};
type Way = keyof typeof WAYS;
const CASES = BOTH.flatMap(([work]) => (Object.keys(WAYS) as Way[]).map((way) => [work, way] as const));

const question = (locale: Locale = 'en') => screen.findByRole('alertdialog', { name: TEXTS[locale].title });
const button = (dialog: HTMLElement, key: 'leave.stay' | 'leave.leave', locale: Locale = 'en') => within(dialog).getByRole('button', { name: MESSAGES[locale][key] });
const asksOnReload = () => !window.dispatchEvent(new Event('beforeunload', { cancelable: true }));

/** Goes by a link and arrives without a question. */
async function leavesFreely(page: Page) {
  await WAYS['a link'].go(page);
  expect(await screen.findByText('Command page')).toBeInTheDocument();
  expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument();
}

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(new Date('2027-03-15T10:00:00Z'));
});

afterEach(() => vi.useRealTimers());

describe.each(CASES)('unsaved %s and %s', (work, way) => {
  it('asks first, with Stay focused; Stay keeps the work', async () => {
    const page = open();
    await WORK[work].change(page);

    await WAYS[way].go(page);

    const dialog = await question();
    expect(dialog).toHaveTextContent(TEXTS.en.message);
    await waitFor(() => expect(button(dialog, 'leave.stay')).toHaveFocus());
    await page.user.click(button(dialog, 'leave.stay'));
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());
    expect(page.router.state.location.pathname).toBe('/annual-report');
    expect(screen.getByRole('combobox', { name: 'Fiscal year' })).toHaveValue('2026-01-01');
    expect(screen.getByRole('combobox', { name: 'Report form' })).toHaveValue('T-AR');
    await WORK[work].kept();
  });

  it('Leave goes on', async () => {
    const page = open();
    await WORK[work].change(page);

    await WAYS[way].go(page);
    await page.user.click(button(await question(), 'leave.leave'));

    await WAYS[way].arrived();
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());
  });
});

describe.each(BOTH)('unsaved %s', (work) => {
  it('asks in Estonian', async () => {
    const page = open('et');
    await WORK[work].change(page, 'et');
    await WAYS['a link'].go(page);

    const dialog = await question('et');
    expect(dialog).toHaveTextContent(TEXTS.et.message);
    await page.user.click(button(dialog, 'leave.stay', 'et'));
    await WORK[work].kept('et');
  });

  it('makes the browser ask before a reload, and looking at another tab of the page asks nothing', async () => {
    const page = open();
    await screen.findByRole('tab', { name: 'Statements' });
    expect(asksOnReload()).toBe(false);
    await WORK[work].change(page);
    expect(asksOnReload()).toBe(true);

    await page.user.click(screen.getByRole('tab', { name: 'Statements' }));

    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument();
    expect(asksOnReload(), 'the work is still unsaved behind the other tab').toBe(true);
  });

  it('given up for another fiscal year is asked about once', async () => {
    const page = open();
    await WORK[work].change(page);
    await WAYS['another fiscal year'].go(page);
    await page.user.click(button(await question(), 'leave.leave'));
    await WAYS['another fiscal year'].arrived();
    await WORK[work].gone();

    expect(asksOnReload()).toBe(false);
    await leavesFreely(page);
  });
});

/** Saves the work of a tab; the mapping asks for a confirmation. */
async function save({ user }: Page, work: keyof typeof WORK) {
  await user.click(screen.getByRole('button', { name: work === 'mapping' ? 'Save mapping' : 'Save comparatives' }));
  if (work === 'mapping') await user.click(within(await screen.findByRole('dialog', { name: 'Save this mapping?' })).getByRole('button', { name: 'Save' }));
}

describe.each(BOTH)('nothing is asked about %s', (work) => {
  it('that was opened and not changed', async () => {
    const page = open();
    await page.user.click(await screen.findByRole('tab', { name: tabName('en', work) }));
    if (work === 'mapping') await picker();
    await leavesFreely(page);
  });

  it('that was changed back', async () => {
    const page = open();
    await WORK[work].change(page);
    if (work === 'mapping') await page.user.selectOptions(await picker(), '');
    else await page.user.clear(cash());
    await leavesFreely(page);
  });

  it('that is saved, until it is changed again', async () => {
    const page = open();
    await WORK[work].change(page);
    await save(page, work);
    await screen.findByText(work === 'mapping' ? 'The mapping is saved.' : 'The comparatives are saved.');
    await waitFor(() => expect(asksOnReload()).toBe(false));

    if (work === 'mapping') {
      await waitFor(async () => expect(await picker()).toBeEnabled());
      await page.user.selectOptions(await picker(), 'CASH');
    } else await page.user.type(cash(), '1');
    expect(asksOnReload()).toBe(true);
  });

  it('that waits for approval: it is not lost', async () => {
    const page = open();
    await WORK[work].change(page);
    page.client.execute.mockResolvedValueOnce(result({ status: 'pending-approval', approvalId: 'apr-1' }));
    await save(page, work);
    await waitFor(() => expect(asksOnReload()).toBe(false));
    await leavesFreely(page);
  });
});

it('Stay puts the focus back on the field', async () => {
  const page = open();
  await WORK.comparatives.change(page);
  await WAYS['a link'].go(page);
  await page.user.click(button(await question(), 'leave.stay'));
  await waitFor(() => expect(cash()).toHaveFocus());
});

it('a save of comparatives without an answer is still asked about', async () => {
  const page = open();
  await WORK.comparatives.change(page);
  page.client.execute.mockRejectedValueOnce(new Error('network'));
  await save(page, 'comparatives');
  await screen.findByText(MESSAGES.en['form.requestFailed']);
  expect(asksOnReload()).toBe(true);
});

it('a figure that is not a number is unsaved too', async () => {
  const page = open();
  await page.user.click(await screen.findByRole('tab', { name: 'Comparatives' }));
  await page.user.type(cash(), 'abc');
  expect(asksOnReload()).toBe(true);
  await page.user.clear(cash());
  expect(asksOnReload()).toBe(false);
});

it('another start of the prior year is unsaved, until it is the same again', async () => {
  const page = open();
  await page.user.click(await screen.findByRole('tab', { name: 'Comparatives' }));
  const start = screen.getByLabelText<HTMLInputElement>('Prior year start');
  const was = start.value;
  fireEvent.change(start, { target: { value: '2025-02-01' } });
  expect(asksOnReload()).toBe(true);
  fireEvent.change(start, { target: { value: was } });
  expect(asksOnReload()).toBe(false);
});

it.each([
  ['mapping', 'comparatives'],
  ['comparatives', 'mapping'],
] as const)('unsaved work in both tabs: once the %s is saved, the %s is still asked about', async (first, second) => {
  const page = open();
  await WORK[second].change(page);
  await WORK[first].change(page);
  await save(page, first);
  await screen.findByText(first === 'mapping' ? 'The mapping is saved.' : 'The comparatives are saved.');
  await WAYS['another fiscal year'].go(page);
  await page.user.click(button(await question(), 'leave.stay'));
  await page.user.click(screen.getByRole('tab', { name: tabName('en', second) }));
  await WORK[second].kept();
});

/** The next save waits for the function returned, which commits it or answers that it is refused. */
function holdSave({ client }: Page) {
  let answer = (_commit: boolean) => {};
  const committed = new Promise<boolean>((resolve) => (answer = resolve));
  const run = client.execute.getMockImplementation()!;
  client.execute.mockImplementationOnce(async (...args) => ((await committed) ? run(...args) : refused({ code: 'test.refused', message: 'No.' })));
  return (commit: boolean) => act(async () => answer(commit));
}

describe.each([
  ['mapping', 'a link'],
  ['comparatives', 'a link'],
  ['comparatives', 'another fiscal year'],
  ['comparatives', 'another report form'],
] as const)('leaving by the question while a save of %s is in flight (%s)', (work, way) => {
  it('goes on by itself once it is committed', async () => {
    const page = open();
    await WORK[work].change(page);
    const answer = holdSave(page);
    await save(page, work);
    await WAYS[way].go(page);
    await question();

    await answer(true);

    await WAYS[way].arrived();
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());
  });

  it('still asks when it is refused', async () => {
    const page = open();
    await WORK[work].change(page);
    const answer = holdSave(page);
    await save(page, work);
    await WAYS[way].go(page);
    await question();

    await answer(false);

    await page.user.click(button(await question(), 'leave.stay'));
    await WORK[work].kept();
    expect(asksOnReload()).toBe(true);
  });
});

describe('a save of the mapping without an answer', () => {
  /** Saves, gets no answer and closes the dialog; the page then reads the mapping again. */
  async function unanswered(page: Page, arrives: boolean) {
    const run = page.client.execute.getMockImplementation()!;
    page.client.execute.mockImplementationOnce(async (...args) => {
      if (arrives) await run(...args);
      throw new Error('network');
    });
    await WORK.mapping.change(page);
    await save(page, 'mapping');
    const dialog = screen.getByRole('dialog', { name: 'Save this mapping?' });
    await within(dialog).findByText(MESSAGES.en['form.requestFailed']);
    expect(asksOnReload()).toBe(true);
    await page.user.click(within(dialog).getByRole('button', { name: 'Cancel' }));
    await waitFor(async () => expect(await picker()).toBeEnabled());
  }

  it('that did not arrive is still asked about', async () => {
    const page = open();
    await unanswered(page, false);
    await WAYS['a link'].go(page);
    await page.user.click(button(await question(), 'leave.stay'));
    await WORK.mapping.kept();
  });

  it('that arrived is not', async () => {
    const page = open();
    await unanswered(page, true);
    await leavesFreely(page);
  });
});

it('a line that somebody else changed just after the save is unsaved again', async () => {
  const world = arUnmapped();
  const page = open('en', world);
  await WORK.mapping.change(page);
  const run = page.client.execute.getMockImplementation()!;
  page.client.execute.mockImplementationOnce(async (...args) => {
    const answer = await run(...args);
    world.mapping['1700'] = 'CASH';
    return answer;
  });
  await save(page, 'mapping');
  await waitFor(async () => expect(await picker()).toBeEnabled());
  await waitFor(() => expect(screen.queryByText('The mapping is saved.')).not.toBeInTheDocument());
  await WORK.mapping.kept();
  // The tab tells the page, and the page its guard, in the renders after the one that shows it.
  await waitFor(() => expect(asksOnReload()).toBe(true));
});

describe.each([
  ['another fiscal year', 'Fiscal year'],
  ['another report form', 'Report form'],
] as const)('the focus after the question about %s', (way, field) => {
  it.each(['leave.stay', 'leave.leave'] as const)('is on the field again (%s)', async (key) => {
    const page = open();
    await WORK.comparatives.change(page);
    await WAYS[way].go(page);
    await page.user.click(button(await question(), key));
    await waitFor(() => expect(screen.getByRole('combobox', { name: field })).toHaveFocus());
  });
});

it.each([
  ['in another order', (years: ArList['fiscalYears']) => years.map((y) => ({ ...y, ended: y.start === '2027-01-01' }))],
  ['without the year shown', (years: ArList['fiscalYears']) => years.filter((y) => y.start !== '2026-01-01')],
])('a list of years read again %s keeps the year and the work on it', async (_how, change) => {
  const page = open('en', arGivens()); // without errors, so that it can be filed
  await WORK.comparatives.change(page);
  // A filing without an answer has the list read again.
  await page.user.click(screen.getByRole('button', { name: 'Record filing' }));
  const dialog = await screen.findByRole('dialog', { name: 'Record the filing?' });
  await page.user.click(within(dialog).getByRole('checkbox'));
  page.client.execute.mockRejectedValueOnce(new Error('network'));
  await page.user.click(within(dialog).getByRole('button', { name: MESSAGES.en['annualReport.filing.confirm'] }));
  await within(dialog).findByText(MESSAGES.en['form.requestFailed']);
  const read = page.client.listAnnualReports.getMockImplementation()!;
  let answered = false;
  page.client.listAnnualReports.mockImplementationOnce(async (...args) => {
    const list = await read(...args);
    answered = true;
    return { ...list, fiscalYears: change(list.fiscalYears), definitions: [...list.definitions].reverse() };
  });

  await page.user.click(within(dialog).getByRole('button', { name: 'Cancel' }));

  await waitFor(() => expect(answered).toBe(true));
  await waitFor(() => expect(screen.getAllByRole('option', { name: /report/ })[0]).toHaveTextContent('Second report'));
  expect(screen.getByRole('combobox', { name: 'Fiscal year' })).toHaveValue('2026-01-01');
  expect(screen.getByRole('combobox', { name: 'Report form' })).toHaveValue('T-AR');
  await WORK.comparatives.kept();
});

describe.each(BOTH)('unsaved %s and another company (#1009)', (work) => {
  it('asks the page\'s own question; Stay keeps the work, Leave switches', async () => {
    const switches: string[] = [];
    const client = annualReportClient(arUnmapped());
    auth.user = userWith(FILER_SCOPES);
    session.value = sessionWith(client);
    const place: { current: ((go: () => void) => void) | null } = { current: null };
    const page = { client, ...renderAnnualReport('en', (ui) => <AskFirstContext.Provider value={place}>{ui}</AskFirstContext.Provider>) };
    await screen.findByRole('tab', { name: tabName('en', work) });
    expect(place.current, 'nothing to ask on a page without unsaved work').toBeNull();
    await WORK[work].change(page);

    act(() => place.current!(() => switches.push('other')));
    await page.user.click(button(await question(), 'leave.stay'));
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());
    await WORK[work].kept();
    expect(switches).toEqual([]);

    act(() => place.current!(() => switches.push('other')));
    await page.user.click(button(await question(), 'leave.leave'));
    expect(switches).toEqual(['other']);
  });
});
