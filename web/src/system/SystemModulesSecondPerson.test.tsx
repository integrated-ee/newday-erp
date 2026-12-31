import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router';
import type { Company } from '../api/client';
import type { SystemClient, SystemModules } from '../api/system';
import type { AuthUser } from '../auth/auth';
import type { CommandResult, Locale } from '../contracts/types';
import { ServerTextContext } from '../i18n/serverText';
import type { Session } from '../shell/session';
import { fakeClient, refused, result } from '../test/fixtures';
import { givenPhone } from '../test/phone';
import { renderIn } from '../test/render';
import { systemAnswer } from '../test/systemFixtures';
import { realCatalog, realMessages } from '../test/warningFixtures';
import { SystemModulesPage } from './SystemModulesPage';

/*
 * Spec docs/specs/second-person-setting.md decision 9, SP21 (#1107): Setup → System and modules says whether the company needs a
 * second person, and whoever may run `policy.set-second-person` changes it there, with a reason and after a preview.
 */

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('../shell/session', () => ({ useSession: () => session.value }));

afterEach(() => vi.unstubAllGlobals());

const DEMO: Company = { id: 'demo', name: 'Demo OÜ', registrationNumber: '12345678', baseCurrency: 'EUR', timeZone: 'Europe/Tallinn' };
const COMMAND = 'policy.set-second-person';
const REASON = 'I am the only one here';

const WORDS = {
  en: {
    label: 'Second person',
    required: 'Required',
    notNeeded: 'Not needed',
    change: 'Change',
    reason: /^Reason/,
    simulate: 'Simulate',
    apply: 'Apply',
    warning: "One person can now approve their own requests and confirm a vendor's new bank account alone. Keep calling the vendor on the number you have on file.",
    signIn: 'Sign out and sign in again, then try once more.',
  },
  et: {
    label: 'Teine inimene',
    required: 'Nõutav',
    notNeeded: 'Pole vaja',
    change: 'Muuda',
    reason: /^Põhjus/,
    simulate: 'Simuleeri',
    apply: 'Rakenda',
    warning: 'Nüüd saab üks inimene oma taotlusi ise kinnitada ja tarnija uue pangakonto üksi kinnitada. Helista tarnijale alati numbril, mis sul juba on.',
    signIn: 'Logi välja ja uuesti sisse, siis proovi uuesti.',
  },
} as const;

const WARNING = { code: 'policy.second-person-off', message: 'Server text', field: null, rule: null, suggestion: null, args: null };

/** The page's server: it answers the setting as it is, and a commit changes it. */
function given({ required = true, permitted = true }: { required?: boolean; permitted?: boolean } = {}) {
  const state = { required };
  const answer = (): SystemModules => ({ ...systemAnswer({ country: 'EE', ee: 11, eu: 1 }), secondPersonRequired: state.required }) as unknown as SystemModules;
  const client = Object.assign(fakeClient(), { getSystemModules: vi.fn<SystemClient['getSystemModules']>(async () => answer()) });
  const answered = (status: CommandResult['status'], wanted: unknown) => result({ status, warnings: wanted === false && state.required ? [WARNING] : [] });
  client.simulate.mockImplementation(async (_, payload) => answered('simulated', payload.required));
  client.execute.mockImplementation(async (_, payload) => {
    const done = answered('committed', payload.required);
    state.required = payload.required === true;
    return done;
  });
  const scopes = ['setup.admin'];
  auth.user = { id: 'p-1', name: 'Dev Admin', email: 'admin@dev', tenant: 'dev', scopes, accessToken: 'dev:admin@dev' };
  session.value = {
    client,
    catalog: realCatalog,
    views: [],
    companies: [DEMO],
    company: DEMO,
    switchCompany: () => {},
    commandLabel: (name) => realCatalog.commands.find((c) => c.name === name)?.label.en ?? name,
    userScopes: scopes,
    permitted: (name) => permitted || name !== COMMAND,
    operationPermitted: () => true,
  };
  return client;
}

function renderPage(locale: Locale) {
  return renderIn(
    <ServerTextContext.Provider value={realMessages}>
      <MemoryRouter initialEntries={['/setup/system']}>
        <Routes>
          <Route path="/setup/system" element={<SystemModulesPage />} />
        </Routes>
      </MemoryRouter>
    </ServerTextContext.Provider>,
    locale,
  );
}

const pageText = () => (document.body.textContent ?? '').replace(/\s+/g, ' ');

/** The row says the value right after its name. */
const shows = (label: string, value: string) => waitFor(() => expect(pageText().replaceAll(' ', '')).toContain((label + value).replaceAll(' ', '')));

/** Opens the form and writes the reason. */
async function openForm(locale: Locale, value: string) {
  const words = WORDS[locale];
  await shows(words.label, value);
  fireEvent.click(await screen.findByRole('button', { name: words.change }));
  const dialog = await screen.findByRole('dialog');
  fireEvent.change(await within(dialog).findByLabelText(words.reason), { target: { value: REASON } });
  return dialog;
}

describe('SP21: the second person on System and modules', () => {
  it.each([
    ['en', false],
    ['en', true],
    ['et', false],
    ['et', true],
  ] as const)('is turned off with a reason, after a preview with its warning, in %s (phone: %s)', async (locale, phone) => {
    if (phone) givenPhone();
    const words = WORDS[locale];
    const client = given();
    renderPage(locale);
    const dialog = await openForm(locale, words.required);

    fireEvent.click(within(dialog).getByRole('button', { name: words.simulate }));
    expect(await within(dialog).findByText(words.warning, { exact: false })).toBeInTheDocument();
    expect(client.execute).not.toHaveBeenCalled();
    const apply = within(dialog).getByRole('button', { name: words.apply });
    await waitFor(() => expect(apply).toBeEnabled());
    fireEvent.click(apply);

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    await shows(words.label, words.notNeeded);
    const [simulated, executed] = [client.simulate.mock.calls.at(-1)!, client.execute.mock.calls[0]!];
    for (const [command, payload, company] of [simulated, executed]) {
      expect([command, company]).toEqual([COMMAND, 'demo']);
      expect(payload).toMatchObject({ required: false });
      expect(JSON.stringify(payload)).toContain(REASON);
    }
    // What was previewed is what is committed (ADR 0001 point 6).
    expect(executed[1].commandId).toBe(simulated[1].commandId);
  });

  it.each(['en', 'et'] as const)('is turned on again with the opposite value and no warning, in %s', async (locale) => {
    const words = WORDS[locale];
    const client = given({ required: false });
    renderPage(locale);
    const dialog = await openForm(locale, words.notNeeded);

    fireEvent.click(within(dialog).getByRole('button', { name: words.simulate }));
    const apply = within(dialog).getByRole('button', { name: words.apply });
    await waitFor(() => expect(apply).toBeEnabled());
    expect(pageText()).not.toContain(words.warning);
    fireEvent.click(apply);

    await shows(words.label, words.required);
    expect(client.execute.mock.calls[0]![1]).toMatchObject({ required: true });
  });

  it.each(['en', 'et'] as const)('says to sign in again when the sign-in is too old, in %s', async (locale) => {
    const words = WORDS[locale];
    const client = given();
    const tooOld = refused({ code: 'kernel.recent-sign-in-required', message: 'Server text', field: null, rule: null, suggestion: null, args: null });
    client.simulate.mockImplementation(async () => tooOld);
    client.execute.mockImplementation(async () => tooOld);
    renderPage(locale);
    const dialog = await openForm(locale, words.required);

    fireEvent.click(within(dialog).getByRole('button', { name: words.simulate }));

    expect(await within(dialog).findByText(words.signIn, { exact: false })).toBeInTheDocument();
    expect(within(dialog).getByRole('button', { name: words.apply })).toBeDisabled();
    expect(client.execute).not.toHaveBeenCalled();
  });

  it.each(['en', 'et'] as const)('shows the value, but no Change, to whoever may not run the command, in %s', async (locale) => {
    const words = WORDS[locale];
    given({ required: false, permitted: false });
    renderPage(locale);
    await shows(words.label, words.notNeeded);
    expect(screen.queryByRole('button', { name: words.change })).toBeNull();
  });
});
