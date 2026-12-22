import { screen } from '@testing-library/react';
import type { AuthUser } from '../auth/auth';
import type { TypedError } from '../contracts/types';
import type { Session } from '../shell/session';
import { AR_ON, arGivens, arNextFiling, arUnmapped, type ArWorld } from '../test/annualReportFixtures';
import { annualReportClient, FILER_SCOPES, renderAnnualReport, sessionWith } from '../test/annualReportPages';
import { userWith } from '../test/vatReturnPages';

// docs/specs/annual-report.md AR74 (E18, #822): wherever the page offers the file for download, the current one or one
// filed earlier, it says that the register's acceptance is not proven and what to do about it. The server sends that as a
// warning; its texts come from the generated catalogue, so the page itself names no country.

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('../shell/session', () => ({ useSession: () => session.value }));

const UNPROVEN: TypedError = {
  code: 'localization.ee.annual-report-acceptance-unproven',
  message: 'The text the server sends beside the code.',
  field: 'definition',
  rule: 'acceptance-proven',
  args: {},
};

/** The page over `world`, whose report also has the warning. */
function render(world: ArWorld, locale: 'en' | 'et') {
  const client = annualReportClient(world);
  const read = client.getAnnualReport.getMockImplementation()!;
  client.getAnnualReport.mockImplementation(async (...args) => {
    const preview = await read(...args);
    return { ...preview, warnings: [...preview.warnings, UNPROVEN] };
  });
  auth.user = userWith(FILER_SCOPES);
  session.value = sessionWith(client);
  return renderAnnualReport(locale);
}

/** Whether a person sees the text now. The panels of the other tabs stay in the document, hidden, and do not count. */
function shown(text: string): boolean {
  return screen.queryAllByText(text, { exact: false }).some((element) => {
    try {
      expect(element).toBeVisible();
      return true;
    } catch {
      return false;
    }
  });
}

/** The buttons with one of these names that a person can use now: a disabled *Download* offers no file. */
const usable = (...names: string[]) =>
  names.flatMap((name) => screen.queryAllByRole<HTMLButtonElement>('button', { name })).filter((button) => !button.disabled && button.getAttribute('aria-disabled') !== 'true');

/** The year has one filing, so there is a file to download even when the current report has an error. */
function filedOnce(world: ArWorld): ArWorld {
  world.filings.push(arNextFiling(arGivens(), AR_ON)!);
  return world;
}

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(new Date('2027-03-15T10:00:00Z'));
});

afterEach(() => vi.useRealTimers());

const TEXTS = {
  en: {
    notice: 'It has not been proven yet that the e-Business Register accepts this file.',
    nextStep: "After the upload, compare the portal's figures with this report before signing: the file has whole euros, so a figure can differ by less than one euro. If the portal refuses the file, enter the figures by hand.",
    current: 'Download',
    filed: 'Download the file of filing 1',
  },
  et: {
    notice: 'Ei ole veel tõendatud, et e-äriregister selle faili vastu võtab.',
    nextStep: 'Pärast üleslaadimist võrdle enne allkirjastamist portaali arve selle aruandega: fail on täiseurodes, seega võib arv erineda vähem kui ühe euro võrra. Kui portaal faili ei võta, sisesta arvud käsitsi.',
    current: 'Laadi alla',
    filed: 'Laadi alla esitamise nr 1 fail',
  },
} as const;

describe('AR74 acceptance is not proven', () => {
  it.each([
    ['en', 'with a current file', () => filedOnce(arGivens()), true],
    ['et', 'with a current file', () => filedOnce(arGivens()), true],
    ['en', 'with an error and a file filed earlier', () => filedOnce(arUnmapped()), false],
    ['et', 'with an error and a file filed earlier', () => filedOnce(arUnmapped()), false],
  ] as const)('is said on every tab that offers a file (%s, %s)', async (locale, _case, world, hasCurrent) => {
    const { notice, nextStep, current, filed } = TEXTS[locale];
    const { user } = render(world(), locale);
    await screen.findByRole('button', { name: filed });
    const tabs = screen.getAllByRole('tab').map((tab) => tab.textContent);
    expect(tabs).toHaveLength(3);

    let offered = 0;
    for (const name of tabs) {
      await user.click(screen.getByRole('tab', { name: name! }));
      await screen.findByRole('tabpanel', { name: name! });
      if (usable(current, filed).length === 0) continue;
      offered += 1;
      expect({ tab: name, notice: shown(notice), nextStep: shown(nextStep) }).toEqual({ tab: name, notice: true, nextStep: true });
    }

    // The scenario is about something: the filed file is offered, and the current one unless the report has an error.
    expect(offered).toBeGreaterThan(0);
    await user.click(screen.getByRole('tab', { name: tabs[0]! }));
    expect(usable(filed)).toHaveLength(1);
    expect(usable(current)).toHaveLength(hasCurrent ? 1 : 0);
  });
});
