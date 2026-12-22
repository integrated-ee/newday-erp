import { act, screen, waitFor, within } from '@testing-library/react';
import type { AuthUser } from '../auth/auth';
import type { Locale } from '../contracts/types';
import { MESSAGES } from '../i18n/messages';
import type { Session } from '../shell/session';
import { arUnmapped } from '../test/annualReportFixtures';
import { annualReportClient, FILER_SCOPES, renderAnnualReport, sessionWith } from '../test/annualReportPages';
import { result } from '../test/fixtures';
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

function open(locale: Locale = 'en') {
  const client = annualReportClient(arUnmapped(), [{ code: 'T-B', en: 'Second report', et: 'Teine aruanne' }]);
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
