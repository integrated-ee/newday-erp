import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { AuthUser } from '../auth/auth';
import type { Locale } from '../contracts/types';
import { fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { AppFrame } from './AppFrame';
import type { Session } from './session';

// docs/specs/company-archive.md CA53 and CA60 (#699) on the REAL generated metadata (contracts/ui-metadata.json): the
// two commands are in the UI metadata with their labels, hints and keywords in both languages and ask for a reason, the
// refusals have a text and a next step in both languages, and Ctrl+K finds "Archive company" by "archive", "hide",
// "arhiveeri" and "peida". These fail until the contracts are regenerated with the new commands.

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));
const raw = parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')) as {
  commands: { name: string; hints?: { en?: string; et?: string } }[];
};

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('./session', () => ({ useSession: () => session.value }));

const command = (name: string) => catalog.commands.find((c) => c.name === name);

describe('CA60: the generated UI metadata has the two commands and their refusals', () => {
  it('CA60 company.archive and company.unarchive have their labels in both languages and ask for a reason', () => {
    const archive = command('company.archive');
    const unarchive = command('company.unarchive');
    expect(archive, 'company.archive is in the UI metadata').toBeDefined();
    expect(unarchive, 'company.unarchive is in the UI metadata').toBeDefined();
    expect(archive!.label).toEqual({ en: 'Archive company', et: 'Arhiveeri ettevõte' });
    expect(unarchive!.label).toEqual({ en: 'Unarchive company', et: 'Taasta ettevõte arhiivist' });
    expect(archive!.requiresReason).toBe(true);
    expect(unarchive!.requiresReason).toBe(true);
    expect(archive!.scopes).toEqual(['setup.admin']);
    expect(unarchive!.scopes).toEqual(['setup.admin']);
  });

  it('CA60, CA59 both have a hint in English and in Estonian (the forms show it)', () => {
    for (const name of ['company.archive', 'company.unarchive']) {
      const hints = raw.commands.find((c) => c.name === name)?.hints;
      expect(hints?.en?.trim(), `${name} English hint`).toBeTruthy();
      expect(hints?.et?.trim(), `${name} Estonian hint`).toBeTruthy();
      expect(hints?.et, `${name} the Estonian hint is not the English one`).not.toBe(hints?.en);
    }
  });

  it('CA60 company.archive has the keywords the palette finds it by', () => {
    const keywords = command('company.archive')?.keywords;
    expect(keywords?.en).toEqual(expect.arrayContaining(['archive', 'hide']));
    expect(keywords?.et).toEqual(expect.arrayContaining(['arhiveeri', 'peida']));
  });

  it('CA60, CA52 the refusals have a text and a next step in both languages', () => {
    for (const code of ['company.archived', 'company.unarchive-needs-person', 'company.archive-restore-not-supported']) {
      const entry = catalog.messages?.errors[code];
      expect(entry, `${code} is in the message catalogue`).toBeDefined();
      expect(entry!.message.en?.trim(), `${code} English text`).toBeTruthy();
      expect(entry!.message.et?.trim(), `${code} Estonian text`).toBeTruthy();
      expect(entry!.nextStep?.en?.trim(), `${code} English next step`).toBeTruthy();
      expect(entry!.nextStep?.et?.trim(), `${code} Estonian next step`).toBeTruthy();
    }
  });
});

function renderFrame(locale: Locale) {
  auth.user = { id: 'p-1', name: 'Dev Admin', email: 'admin@dev', tenant: 'dev', scopes: ['setup.admin'], accessToken: 'dev:admin@dev' };
  const company = { id: 'b', name: 'Beta AS', baseCurrency: 'EUR', archived: false };
  session.value = {
    client: fakeClient(),
    catalog,
    views: [],
    companies: [company, { id: 'c', name: 'Gamma OÜ', baseCurrency: 'EUR', archived: false }],
    company,
    switchCompany: () => {},
    commandLabel: (name) => catalog.commands.find((c) => c.name === name)?.label[locale] ?? name,
    userScopes: ['setup.admin'],
    permitted: (name) => name === 'company.archive' || name === 'company.unarchive',
  };
  return renderIn(
    <MemoryRouter initialEntries={['/']}>
      <Routes>
        <Route element={<AppFrame />}>
          <Route path="/" element={<p>Page body</p>} />
        </Route>
      </Routes>
    </MemoryRouter>,
    locale,
  );
}

describe('CA53: "Archive company" is found in the palette', () => {
  it.each([
    ['en', 'archive', 'Archive company'],
    ['en', 'hide', 'Archive company'],
    ['et', 'arhiveeri', 'Arhiveeri ettevõte'],
    ['et', 'peida', 'Arhiveeri ettevõte'],
  ] as const)('CA53 (%s) Ctrl+K "%s" offers %s', async (locale, word, label) => {
    const { user } = renderFrame(locale);
    await screen.findByText('Page body');

    await user.keyboard('{Control>}k{/Control}');
    const dialog = await screen.findByRole('dialog');
    await user.type(within(dialog).getByRole('combobox'), word);

    expect(await within(dialog).findByRole('option', { name: new RegExp(label) })).toBeInTheDocument();
  });
});
