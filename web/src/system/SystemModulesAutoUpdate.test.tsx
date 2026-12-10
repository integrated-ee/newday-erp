import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { Company } from '../api/client';
import type { SystemClient, SystemModules } from '../api/system';
import type { AuthUser } from '../auth/auth';
import type { Locale } from '../contracts/types';
import type { Session } from '../shell/session';
import { fakeClient, result, UUID } from '../test/fixtures';
import { renderIn } from '../test/render';
import {
  SYSTEM_EE_JSON,
  SYSTEM_EE_NEEDS_CONFIRMATION_JSON,
  SYSTEM_EE_NEEDS_CONFIRMATION_READ_JSON,
  SYSTEM_EE_REFUSED_JSON,
  SYSTEM_EE_UPDATED_UNREAD_JSON,
} from '../test/systemFixtures';
import { SystemModulesPage } from './SystemModulesPage';

// docs/specs/auto-pack-updates.md §7, AP62-AP66 (#505): the System modules page shows each pack's status from the
// server (Needs confirmation, Automatic update refused), the notice of an unread automatic update under the packs table
// (role="status") with Mark as read and a link to the activity log, offered only when permitted. The answers are the
// server's JSON (systemFixtures); the harness is SystemModulesPage.test.tsx's.

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('../shell/session', () => ({ useSession: () => session.value }));

const realCatalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));

const DEMO: Company = { id: 'demo', name: 'Demo OÜ', registrationNumber: '12345678', baseCurrency: 'EUR', timeZone: 'Europe/Tallinn' };

const answer = (json: string) => JSON.parse(json) as SystemModules;

function systemClient(...json: string[]) {
  const answers = [...json];
  const base = fakeClient();
  const system = {
    getSystemModules: vi.fn<SystemClient['getSystemModules']>(async () => answer(answers.length > 1 ? answers.shift()! : answers[0]!)),
  };
  return Object.assign(base, system);
}

type FakeSystemClient = ReturnType<typeof systemClient>;

function given(json: string | string[], options: { notPermitted?: readonly string[]; scopes?: readonly string[] } = {}): FakeSystemClient {
  const client = systemClient(...(Array.isArray(json) ? json : [json]));
  const scopes = options.scopes ?? ['setup.admin', 'customer.write'];
  const notPermitted = options.notPermitted ?? [];
  auth.user = { id: 'p-1', name: 'Dev Admin', email: 'admin@dev', tenant: 'dev', scopes: [...scopes], accessToken: 'dev:admin@dev' };
  session.value = {
    client,
    catalog: realCatalog,
    views: [],
    companies: [DEMO],
    company: DEMO,
    switchCompany: () => {},
    commandLabel: (name) => realCatalog.commands.find((c) => c.name === name)?.label.en ?? name,
    userScopes: scopes,
    permitted: (name) => !notPermitted.includes(name),
    operationPermitted: () => true,
  };
  return client;
}

function renderPage(locale: Locale = 'en') {
  return renderIn(
    <MemoryRouter initialEntries={['/setup/system']}>
      <Routes>
        <Route path="/setup/system" element={<SystemModulesPage />} />
      </Routes>
    </MemoryRouter>,
    locale,
  );
}

const text = (element: Element | null) => (element?.textContent ?? '').replace(/\s+/g, ' ').trim();

function cells(row: HTMLElement): string[] {
  return [...row.querySelectorAll('th, td')].map((cell) => text(cell));
}

function row(table: HTMLElement, first: string): HTMLElement {
  const found = within(table)
    .getAllByRole('row')
    .slice(1)
    .filter((r) => (cells(r)[0] ?? '').startsWith(first));
  if (found.length !== 1) throw new Error(`Expected one row starting with ${first}; found ${found.length}.`);
  return found[0]!;
}

/** The notice of pack `code`: the status region that names it. */
function notice(code: string): HTMLElement | undefined {
  return screen.queryAllByRole('status').find((n) => text(n).includes(` ${code} `) && /automatic|automaat/i.test(text(n)));
}

// ---- AP62 -----------------------------------------------------------------------------------------------------------------

describe('AP62 an automatic update that left changes waiting', () => {
  it('shows Needs confirmation with Update pack, and the notice with what was added and what waits', async () => {
    given(SYSTEM_EE_NEEDS_CONFIRMATION_JSON);
    renderPage();

    const packs = await screen.findByRole('table', { name: 'Country packs' });

    const ee = row(packs, 'EE');
    expect(cells(ee).slice(0, 3)).toEqual(['EE', '11', '17']);
    expect(cells(ee)[3]).toContain('Needs confirmation');
    expect(within(ee).getByRole('button', { name: 'Update pack' })).toBeInTheDocument();
    expect(cells(row(packs, 'EU'))[3]).toBe('Up to date');

    const ap = notice('EE');
    expect(ap).toBeDefined();
    const said = text(ap!);
    expect(said).toContain('Pack EE was updated automatically from version 11 to 17.');
    expect(said).toContain('Added: Define number series × 11, Create G/L account × 10, Set inventory posting setup × 1.');
    expect(said).toContain('2 changes to existing data need your confirmation. Update pack shows them before anything changes.');
    expect(within(ap!).getByRole('button', { name: 'Mark as read' })).toBeInTheDocument();
    const log = within(ap!).getByRole('link', { name: 'Activity log' });
    const href = new URL(log.getAttribute('href')!, 'http://localhost');
    expect(href.pathname).toBe('/views/activity.list');
    expect(href.searchParams.get('actorKind')).toBe('system');
    expect(href.searchParams.get('command')).toBe('countrypack.apply-additions');
  });

  it('shows no notice for a pack whose notice was read, but keeps its status', async () => {
    given(SYSTEM_EE_NEEDS_CONFIRMATION_READ_JSON);
    renderPage();

    const packs = await screen.findByRole('table', { name: 'Country packs' });

    expect(cells(row(packs, 'EE'))[3]).toContain('Needs confirmation');
    expect(notice('EE')).toBeUndefined();
    expect(screen.queryByRole('button', { name: 'Mark as read' })).not.toBeInTheDocument();
  });

  it('shows only the added line when nothing waits any more', async () => {
    given(SYSTEM_EE_UPDATED_UNREAD_JSON);
    renderPage();

    const packs = await screen.findByRole('table', { name: 'Country packs' });

    expect(cells(row(packs, 'EE'))).toEqual(['EE', '17', '17', 'Up to date']);
    const said = text(notice('EE')!);
    expect(said).toContain('Pack EE was updated automatically from version 11 to 17.');
    expect(said).not.toContain('need your confirmation');
  });

  it('a pack without a notice shows none (SM36 unchanged)', async () => {
    given(SYSTEM_EE_JSON);
    renderPage();

    await screen.findByRole('table', { name: 'Country packs' });

    expect(notice('EE')).toBeUndefined();
    expect(screen.queryByRole('button', { name: 'Mark as read' })).not.toBeInTheDocument();
  });
});

// ---- AP63 -----------------------------------------------------------------------------------------------------------------

describe('AP63 a refused automatic update', () => {
  it('shows Automatic update refused and the notice names the reasons and that nothing was changed', async () => {
    given(SYSTEM_EE_REFUSED_JSON);
    renderPage();

    const packs = await screen.findByRole('table', { name: 'Country packs' });

    const ee = row(packs, 'EE');
    expect(cells(ee)[3]).toContain('Automatic update refused');
    expect(within(ee).getByRole('button', { name: 'Update pack' })).toBeInTheDocument();
    const said = text(notice('EE')!);
    // A code without a catalogue text is shown as the code.
    expect(said).toContain('The automatic update of pack EE to version 17 was refused: toy.blocked. Nothing was changed. Update pack shows what it needs.');
    expect(said).not.toContain('Added:');
  });
});

// ---- AP64 -----------------------------------------------------------------------------------------------------------------

describe('AP64 Mark as read', () => {
  it('acknowledges the version once, reads again, and the notice is gone while the status stays', async () => {
    const client = given([SYSTEM_EE_NEEDS_CONFIRMATION_JSON, SYSTEM_EE_NEEDS_CONFIRMATION_READ_JSON]);
    client.execute.mockResolvedValue(result({ status: 'committed', events: [{ type: 'countrypack.update-acknowledged', data: { packCode: 'EE', version: 17 } }] }));
    const { user } = renderPage();

    await screen.findByRole('table', { name: 'Country packs' });
    await user.click(within(notice('EE')!).getByRole('button', { name: 'Mark as read' }));

    await waitFor(() => expect(client.getSystemModules).toHaveBeenCalledTimes(2));
    expect(client.execute).toHaveBeenCalledTimes(1);
    const [command, payload, company] = client.execute.mock.calls[0]!;
    expect(command).toBe('countrypack.acknowledge-update');
    expect(company).toBe('demo');
    expect(Object.keys(payload).sort()).toEqual(['commandId', 'packCode', 'version']);
    expect(payload).toMatchObject({ packCode: 'EE', version: 17 });
    expect(payload.commandId).toMatch(UUID);
    expect(client.simulate).not.toHaveBeenCalled();
    await waitFor(() => expect(notice('EE')).toBeUndefined());
    expect(cells(row(screen.getByRole('table', { name: 'Country packs' }), 'EE'))[3]).toContain('Needs confirmation');
  });
});

// ---- AP65 -----------------------------------------------------------------------------------------------------------------

describe('AP65 the accountant', () => {
  it('sees the status and the notice but no Update pack and no Mark as read', async () => {
    given(SYSTEM_EE_NEEDS_CONFIRMATION_JSON, { notPermitted: ['countrypack.apply', 'countrypack.acknowledge-update'], scopes: ['customer.write'] });
    renderPage();

    const packs = await screen.findByRole('table', { name: 'Country packs' });

    expect(cells(row(packs, 'EE'))[3]).toBe('Needs confirmation');
    expect(screen.queryByRole('button', { name: 'Update pack' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Mark as read' })).not.toBeInTheDocument();
  });

  it('Mark as read follows its own permission, not countrypack.apply', async () => {
    given(SYSTEM_EE_NEEDS_CONFIRMATION_JSON, { notPermitted: ['countrypack.acknowledge-update'] });
    renderPage();

    await screen.findByRole('table', { name: 'Country packs' });

    expect(screen.getByRole('button', { name: 'Update pack' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Mark as read' })).not.toBeInTheDocument();
  });
});

// ---- AP66 -----------------------------------------------------------------------------------------------------------------

describe('AP66 in Estonian', () => {
  it('the status, the notice and the button are Estonian', async () => {
    given(SYSTEM_EE_NEEDS_CONFIRMATION_JSON);
    renderPage('et');

    const packs = await screen.findByRole('table', { name: 'Riigipaketid' });

    expect(cells(row(packs, 'EE'))[3]).toContain('Vajab kinnitamist');
    const said = text(notice('EE')!);
    expect(said).toContain('Pakett EE uuendati automaatselt versioonilt 11 versioonile 17.');
    expect(said).toContain('Lisati: Määra numbriseeria × 11, Loo pearaamatu konto × 10, Määra varude konteerimine × 1.');
    expect(said).toContain('2 muudatust olemasolevates andmetes vajavad sinu kinnitust. Uuenda paketti näitab need enne, kui midagi muutub.');
    expect(within(notice('EE')!).getByRole('button', { name: 'Märgi loetuks' })).toBeInTheDocument();
    expect(within(notice('EE')!).getByRole('link', { name: 'Tegevuslogi' })).toBeInTheDocument();
  });

  it('a refusal is Automaatne uuendus tagasi lükatud', async () => {
    given(SYSTEM_EE_REFUSED_JSON);
    renderPage('et');

    const packs = await screen.findByRole('table', { name: 'Riigipaketid' });

    expect(cells(row(packs, 'EE'))[3]).toContain('Automaatne uuendus tagasi lükatud');
    expect(text(notice('EE')!)).toContain('Paketi EE automaatne uuendamine versioonile 17 lükati tagasi: toy.blocked. Midagi ei muudetud. Uuenda paketti näitab, mida see vajab.');
  });
});
