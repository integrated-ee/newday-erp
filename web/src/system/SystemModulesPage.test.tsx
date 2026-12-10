import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { Company } from '../api/client';
import type { SystemClient, SystemModules } from '../api/system';
import type { AuthUser } from '../auth/auth';
import type { CommandResult, Locale } from '../contracts/types';
import type { Session } from '../shell/session';
import { fakeClient, refused, result, UUID } from '../test/fixtures';
import { renderIn } from '../test/render';
import { SYSTEM_DE_JSON, SYSTEM_EE_BEHIND_JSON, SYSTEM_EE_JSON, SYSTEM_EE_NOT_APPLIED_JSON } from '../test/systemFixtures';
import { SystemModulesPage } from './SystemModulesPage';

// docs/specs/system-modules.md SM36-SM43 (#408): Setup → System and modules at /setup/system. The core's versions, the
// installed modules and what they provide, the company's country, localizations, packs and extension points; the pack
// update previews with simulate and applies the same payload with execute, offered only when permitted.

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('../shell/session', () => ({ useSession: () => session.value }));

/** The generated UI metadata: event labels (Country pack applied, ...) and the localized error messages. */
const realCatalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));

const DEMO: Company = { id: 'demo', name: 'Demo OÜ', registrationNumber: '12345678', baseCurrency: 'EUR', timeZone: 'Europe/Tallinn' };

/** The answer as the client resolves it (the adapter is SM34's; the page tests do not depend on it). */
const answer = (json: string) => JSON.parse(json) as SystemModules;

/** A fake ApiClient that also reads the System and modules answer: each call answers the next JSON, the last repeats. */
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

/** The text of every cell of a row: whitespace runs collapsed, trimmed. */
function cells(row: HTMLElement): string[] {
  return [...row.querySelectorAll('th, td')].map((cell) => (cell.textContent ?? '').replace(/\s+/g, ' ').trim());
}

/** The body row of a table whose first cell starts with `first`. */
function row(table: HTMLElement, first: string): HTMLElement {
  const found = within(table)
    .getAllByRole('row')
    .slice(1)
    .filter((r) => (cells(r)[0] ?? '').startsWith(first));
  if (found.length !== 1) throw new Error(`Expected one row starting with ${first}; found ${found.length}.`);
  return found[0]!;
}

function headers(table: HTMLElement): string[] {
  return within(table)
    .getAllByRole('columnheader')
    .map((h) => (h.textContent ?? '').trim());
}

/** The simulated pack: the applied event, two accounts and a tax category (SM39). */
const SIMULATED: CommandResult = result({
  status: 'simulated',
  events: [
    { type: 'countrypack.applied', data: { packCode: 'EE', version: 11, country: 'EE' }, stream: 'finance.setup-pack/EE' },
    { type: 'account.created', data: { no: '1350', name: 'Maksu- ja Tolliameti ettemaksukonto' } },
    { type: 'tax.category-created', data: { code: 'OUTSIDE-SCOPE' } },
    { type: 'account.created', data: { no: '3520', name: 'Realiseerimata kursivahed' } },
  ],
});

// ---- SM36 the real case -------------------------------------------------------------------------------------------------

describe('SM36 the demo company on EE 11', () => {
  it('asks once with the company and shows the core versions', async () => {
    const client = given(SYSTEM_EE_JSON);
    renderPage();

    const core = await screen.findByRole('table', { name: 'Core' });

    expect(screen.getByRole('heading', { level: 1, name: 'System and modules' })).toBeInTheDocument();
    expect(client.getSystemModules).toHaveBeenCalledTimes(1);
    expect(client.getSystemModules.mock.calls[0]![0]).toBe('demo');
    expect(cells(row(core, 'Version'))).toEqual(['Version', '1.4.0']);
    expect(cells(row(core, 'Commit'))).toEqual(['Commit', '3f2a9c1']);
    expect(cells(row(core, 'Kernel schema'))).toEqual(['Kernel schema', '9']);
    expect(cells(row(core, 'Contract version'))).toEqual(['Contract version', 'sha256:1595b36d17ce1239']);
  });

  it('lists the installed modules with their kind, version and what they provide', async () => {
    given(SYSTEM_EE_JSON);
    renderPage();

    const modules = await screen.findByRole('table', { name: 'Installed modules' });

    expect(headers(modules)).toEqual(['Module', 'Kind', 'Version', 'Provides']);
    const ee = cells(row(modules, 'Localization EE'));
    expect(ee[0]).toContain('localization.ee');
    expect(ee[1]).toBe('Localization');
    expect(ee[2]).toBe('2.3.0');
    expect(ee[3]).toContain('KMD with INF A/B, VD');
    expect(ee[3]).toContain('e-arve 1.2');
    expect(ee[3]).toContain('Estonian reference number 7-3-1');
    const finance = cells(row(modules, 'Finance'));
    expect(finance[0]).toContain('finance');
    expect(finance[1]).toBe('Module');
    // In the server's order.
    expect(within(modules).getAllByRole('row').slice(1).map((r) => cells(r)[0]!.split(' ')[0])).toEqual([
      'Finance', 'Tax', 'Payments', 'Bank', 'E-invoicing', 'Localization', 'Localization', 'Identity', 'System',
    ]);
  });

  it('shows the company, its country and localizations, both packs up to date and who provides the VAT return', async () => {
    given(SYSTEM_EE_JSON);
    renderPage();

    const packs = await screen.findByRole('table', { name: 'Country packs' });

    expect(screen.getByRole('heading', { level: 2, name: 'Company: Demo OÜ' })).toBeInTheDocument();
    expect(screen.getByText('Country: EE')).toBeInTheDocument();
    const localization = screen.getByText(/^Localization: /);
    expect(localization.textContent).toContain('Localization EU');
    expect(localization.textContent).toContain('Localization EE');
    expect(localization.textContent!.indexOf('Localization EU')).toBeLessThan(localization.textContent!.indexOf('Localization EE'));
    expect(headers(packs)).toEqual(['Pack', 'Applied', 'Latest', 'Status']);
    expect(within(packs).getAllByRole('row').slice(1).map(cells)).toEqual([
      ['EU', '1', '1', 'Up to date'],
      ['EE', '11', '11', 'Up to date'],
    ]);
    const points = screen.getByRole('table', { name: 'Extension points' });
    expect(headers(points)).toEqual(['Extension point', 'Provider']);
    const vat = cells(row(points, 'VAT return'));
    expect(vat[1]).toContain('KMD with INF A/B, VD');
    expect(vat[1]).toContain('localization.ee');
    const einvoice = cells(row(points, 'E-invoice format'))[1]!;
    expect(einvoice.indexOf('Peppol')).toBeGreaterThanOrEqual(0);
    expect(einvoice.indexOf('Peppol')).toBeLessThan(einvoice.indexOf('e-arve'));
    expect(screen.queryByRole('button', { name: 'Update pack' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Apply pack' })).not.toBeInTheDocument();
  });

  it('shows — for a build without a commit', async () => {
    const client = given(SYSTEM_EE_JSON);
    client.getSystemModules.mockImplementation(async () => {
      const raw = answer(SYSTEM_EE_JSON);
      return { ...raw, core: { ...raw.core, commit: null } };
    });
    renderPage();

    const core = await screen.findByRole('table', { name: 'Core' });

    expect(cells(row(core, 'Commit'))).toEqual(['Commit', '—']);
  });
});

// ---- SM37 a German company ----------------------------------------------------------------------------------------------

describe('SM37 a German company', () => {
  it('says no pack is installed for DE, no localization and no VAT return provider', async () => {
    given(SYSTEM_DE_JSON);
    renderPage();

    expect(await screen.findByText('No country pack is installed for DE.')).toBeInTheDocument();
    expect(screen.getByText('Country: DE')).toBeInTheDocument();
    expect(screen.getByText('Localization: none')).toBeInTheDocument();
    const points = screen.getByRole('table', { name: 'Extension points' });
    expect(cells(row(points, 'VAT return'))).toEqual(['VAT return', 'No provider']);
    expect(within(points).getAllByRole('row').slice(1).map((r) => cells(r)[1])).toEqual(Array(8).fill('No provider'));
    // The modules installed do not change with the company.
    expect(cells(row(screen.getByRole('table', { name: 'Installed modules' }), 'Localization EE'))[0]).toContain('localization.ee');
  });
});

// ---- SM38 the update button -----------------------------------------------------------------------------------------------

describe('SM38 the update button', () => {
  it('EE behind and permitted: Update available with Update pack; EU up to date without a button', async () => {
    given(SYSTEM_EE_BEHIND_JSON);
    renderPage();

    const packs = await screen.findByRole('table', { name: 'Country packs' });

    const ee = row(packs, 'EE');
    expect(cells(ee).slice(0, 3)).toEqual(['EE', '10', '11']);
    expect(cells(ee)[3]).toContain('Update available');
    expect(within(ee).getByRole('button', { name: 'Update pack' })).toBeInTheDocument();
    expect(within(row(packs, 'EU')).queryByRole('button')).not.toBeInTheDocument();
    expect(cells(row(packs, 'EU'))[3]).toBe('Up to date');
  });

  it('EE behind but countrypack.apply not permitted: Update available without a button', async () => {
    given(SYSTEM_EE_BEHIND_JSON, { notPermitted: ['countrypack.apply'] });
    renderPage();

    const packs = await screen.findByRole('table', { name: 'Country packs' });

    expect(cells(row(packs, 'EE'))[3]).toBe('Update available');
    expect(within(packs).queryByRole('button')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Update pack' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Apply pack' })).not.toBeInTheDocument();
  });

  it('EE not applied and permitted: Not applied with Apply pack', async () => {
    given(SYSTEM_EE_NOT_APPLIED_JSON);
    renderPage();

    const packs = await screen.findByRole('table', { name: 'Country packs' });

    const ee = row(packs, 'EE');
    expect(cells(ee).slice(0, 3)).toEqual(['EE', '—', '11']);
    expect(cells(ee)[3]).toContain('Not applied');
    expect(within(ee).getByRole('button', { name: 'Apply pack' })).toBeInTheDocument();
    expect(within(ee).queryByRole('button', { name: 'Update pack' })).not.toBeInTheDocument();
    expect(within(row(packs, 'EU')).queryByRole('button')).not.toBeInTheDocument();
  });
});

// ---- SM39 preview, then apply ---------------------------------------------------------------------------------------------

describe('SM39 the update preview', () => {
  it('simulates once, lists the events by type, then executes the same payload once and reads again', async () => {
    const client = given([SYSTEM_EE_BEHIND_JSON, SYSTEM_EE_JSON]);
    client.simulate.mockResolvedValue(SIMULATED);
    client.execute.mockResolvedValue(result({ status: 'committed', events: SIMULATED.events }));
    const { user } = renderPage();

    await user.click(await screen.findByRole('button', { name: 'Update pack' }));

    const preview = await screen.findByRole('region', { name: 'Update preview' });
    expect(client.simulate).toHaveBeenCalledTimes(1);
    const [command, payload, company] = client.simulate.mock.calls[0]!;
    expect(command).toBe('countrypack.apply');
    expect(company).toBe('demo');
    expect(Object.keys(payload).sort()).toEqual(['commandId', 'packCode']);
    expect(payload.packCode).toBe('EE');
    expect(payload.commandId).toMatch(UUID);
    expect(within(preview).getAllByRole('listitem').map((li) => (li.textContent ?? '').replace(/\s+/g, ' ').trim())).toEqual([
      'Country pack applied × 1',
      'Account created × 2',
      'Tax category created × 1',
    ]);
    expect(client.execute).not.toHaveBeenCalled();

    await user.click(within(preview).getByRole('button', { name: 'Apply' }));

    expect(await screen.findByText('Pack EE is now at version 11.')).toBeInTheDocument();
    expect(client.execute).toHaveBeenCalledTimes(1);
    expect(client.execute.mock.calls[0]).toEqual(['countrypack.apply', payload, 'demo']);
    expect(client.getSystemModules).toHaveBeenCalledTimes(2);
    expect(screen.queryByRole('region', { name: 'Update preview' })).not.toBeInTheDocument();
    const packs = screen.getByRole('table', { name: 'Country packs' });
    expect(cells(row(packs, 'EE'))).toEqual(['EE', '11', '11', 'Up to date']);
  });

  it('Apply pack (not applied) previews and applies in the same way', async () => {
    const client = given([SYSTEM_EE_NOT_APPLIED_JSON, SYSTEM_EE_JSON]);
    client.simulate.mockResolvedValue(SIMULATED);
    const { user } = renderPage();

    await user.click(await screen.findByRole('button', { name: 'Apply pack' }));
    const preview = await screen.findByRole('region', { name: 'Update preview' });
    await user.click(within(preview).getByRole('button', { name: 'Apply' }));

    expect(await screen.findByText('Pack EE is now at version 11.')).toBeInTheDocument();
    expect(client.execute).toHaveBeenCalledTimes(1);
    expect(client.execute.mock.calls[0]![1]).toEqual(client.simulate.mock.calls[0]![1]);
  });

  it('a type without a catalogue label is shown by its type', async () => {
    const client = given(SYSTEM_EE_BEHIND_JSON);
    client.simulate.mockResolvedValue(result({ status: 'simulated', events: [...SIMULATED.events, { type: 'toy.unlabelled-happened', data: {} }] }));
    const { user } = renderPage();

    await user.click(await screen.findByRole('button', { name: 'Update pack' }));

    const preview = await screen.findByRole('region', { name: 'Update preview' });
    expect(within(preview).getAllByRole('listitem').map((li) => (li.textContent ?? '').replace(/\s+/g, ' ').trim()).at(-1)).toBe('toy.unlabelled-happened × 1');
  });
});

// ---- SM39 amended (review m3, m4): what Apply may claim, and a retry after no answer -----------------------------------

describe('SM39 the result line follows the countrypack.applied event', () => {
  it.each([
    ['refused', refused({ code: 'countrypack.already-applied', message: 'Server English text.', field: 'packCode', rule: 'version-newer' })],
    ['committed without countrypack.applied (held)', result({ status: 'committed', events: [] })],
  ])('an execute %s claims no new version', async (_, outcome) => {
    const client = given([SYSTEM_EE_BEHIND_JSON, SYSTEM_EE_BEHIND_JSON]);
    client.simulate.mockResolvedValue(SIMULATED);
    client.execute.mockResolvedValue(outcome);
    const { user } = renderPage();

    await user.click(await screen.findByRole('button', { name: 'Update pack' }));
    await user.click(within(await screen.findByRole('region', { name: 'Update preview' })).getByRole('button', { name: 'Apply' }));

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    // Let the page settle on whatever it does after the answer (a re-read, an error) before asserting the absence.
    await new Promise((resolve) => setTimeout(resolve, 50));
    expect(screen.queryByText(/is now at version/)).not.toBeInTheDocument();
    expect(cells(row(screen.getByRole('table', { name: 'Country packs' }), 'EE'))[3]).toContain('Update available');
  });

  it('a committed execute with countrypack.applied claims the event\'s version', async () => {
    const client = given([SYSTEM_EE_BEHIND_JSON, SYSTEM_EE_JSON]);
    client.simulate.mockResolvedValue(SIMULATED);
    client.execute.mockResolvedValue(result({ status: 'committed', events: SIMULATED.events }));
    const { user } = renderPage();

    await user.click(await screen.findByRole('button', { name: 'Update pack' }));
    await user.click(within(await screen.findByRole('region', { name: 'Update preview' })).getByRole('button', { name: 'Apply' }));

    expect(await screen.findByText('Pack EE is now at version 11.')).toBeInTheDocument();
  });
});

describe('SM39 execute without an answer', () => {
  it('keeps the preview, and Apply again sends the same payload (same commandId)', async () => {
    const client = given([SYSTEM_EE_BEHIND_JSON, SYSTEM_EE_JSON]);
    client.simulate.mockResolvedValue(SIMULATED);
    client.execute.mockRejectedValueOnce(new TypeError('Failed to fetch')).mockResolvedValueOnce(result({ status: 'committed', events: SIMULATED.events }));
    const { user } = renderPage();

    await user.click(await screen.findByRole('button', { name: 'Update pack' }));
    await user.click(within(await screen.findByRole('region', { name: 'Update preview' })).getByRole('button', { name: 'Apply' }));

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    const preview = await screen.findByRole('region', { name: 'Update preview' });
    expect(screen.queryByText(/is now at version/)).not.toBeInTheDocument();
    await waitFor(() => expect(within(preview).getByRole('button', { name: 'Apply' })).toBeEnabled());

    await user.click(within(preview).getByRole('button', { name: 'Apply' }));

    expect(await screen.findByText('Pack EE is now at version 11.')).toBeInTheDocument();
    expect(client.execute).toHaveBeenCalledTimes(2);
    expect(client.execute.mock.calls[1]).toEqual(client.execute.mock.calls[0]);
    expect(client.execute.mock.calls[0]![1]).toEqual(client.simulate.mock.calls[0]![1]);
    expect(client.simulate).toHaveBeenCalledTimes(1);
  });
});

// ---- SM40 cancel ----------------------------------------------------------------------------------------------------------

describe('SM40 cancel', () => {
  it('closes the preview, runs nothing and offers the button again', async () => {
    const client = given(SYSTEM_EE_BEHIND_JSON);
    client.simulate.mockResolvedValue(SIMULATED);
    const { user } = renderPage();

    await user.click(await screen.findByRole('button', { name: 'Update pack' }));
    const preview = await screen.findByRole('region', { name: 'Update preview' });
    await user.click(within(preview).getByRole('button', { name: 'Cancel' }));

    await waitFor(() => expect(screen.queryByRole('region', { name: 'Update preview' })).not.toBeInTheDocument());
    expect(client.execute).not.toHaveBeenCalled();
    expect(screen.getByRole('button', { name: 'Update pack' })).toBeInTheDocument();
    expect(client.getSystemModules).toHaveBeenCalledTimes(1);
  });
});

// ---- SM41 a refused simulation ---------------------------------------------------------------------------------------------

describe('SM41 a refused simulation', () => {
  it('shows the error and no Apply', async () => {
    const client = given(SYSTEM_EE_BEHIND_JSON);
    client.simulate.mockResolvedValue(refused({ code: 'countrypack.already-applied', message: 'Server English text.', field: 'packCode', rule: 'version-newer' }));
    const { user } = renderPage();

    await user.click(await screen.findByRole('button', { name: 'Update pack' }));

    expect(await screen.findByText('This or a newer version of the pack is already applied.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Apply' })).not.toBeInTheDocument();
    expect(client.execute).not.toHaveBeenCalled();
  });
});

// ---- SM42 Estonian --------------------------------------------------------------------------------------------------------

describe('SM42 in Estonian', () => {
  it('the EE answer: titles, tables, status, button and preview are Estonian', async () => {
    const client = given(SYSTEM_EE_BEHIND_JSON);
    client.simulate.mockResolvedValue(SIMULATED);
    const { user } = renderPage('et');

    const packs = await screen.findByRole('table', { name: 'Riigipaketid' });

    expect(screen.getByRole('heading', { level: 1, name: 'Süsteem ja moodulid' })).toBeInTheDocument();
    expect(screen.getByRole('table', { name: 'Tuum' })).toBeInTheDocument();
    expect(screen.getByRole('table', { name: 'Paigaldatud moodulid' })).toBeInTheDocument();
    expect(screen.getByRole('table', { name: 'Laienduspunktid' })).toBeInTheDocument();
    expect(screen.getByRole('heading', { level: 2, name: 'Ettevõte: Demo OÜ' })).toBeInTheDocument();
    expect(screen.getByText('Riik: EE')).toBeInTheDocument();
    expect(headers(packs)).toEqual(['Pakett', 'Rakendatud', 'Uusim', 'Olek']);
    expect(cells(row(packs, 'EU'))[3]).toBe('Ajakohane');
    expect(cells(row(packs, 'EE'))[3]).toContain('Uuendus saadaval');
    // The module's title in the UI language, its kind in Estonian.
    const ee = cells(row(screen.getByRole('table', { name: 'Paigaldatud moodulid' }), 'Lokaliseering EE'));
    expect(ee[1]).toBe('Lokaliseering');

    await user.click(within(row(packs, 'EE')).getByRole('button', { name: 'Uuenda paketti' }));

    const preview = await screen.findByRole('region', { name: 'Uuenduse eelvaade' });
    expect(within(preview).getAllByRole('listitem')[0]!.textContent?.replace(/\s+/g, ' ').trim()).toBe('Riigipakett rakendatud × 1');
    expect(within(preview).getByRole('button', { name: 'Rakenda' })).toBeInTheDocument();
    expect(within(preview).getByRole('button', { name: 'Loobu' })).toBeInTheDocument();
  });

  it('the DE answer: no pack, no localization, no provider', async () => {
    given(SYSTEM_DE_JSON);
    renderPage('et');

    expect(await screen.findByText('Riigile DE ei ole riigipaketti paigaldatud.')).toBeInTheDocument();
    expect(screen.getByText('Lokaliseering: puudub')).toBeInTheDocument();
    expect(cells(row(screen.getByRole('table', { name: 'Laienduspunktid' }), 'Käibedeklaratsioon'))).toEqual(['Käibedeklaratsioon', 'Pakkuja puudub']);
  });

  it('Apply pack is Rakenda pakett and the result line is Estonian', async () => {
    const client = given([SYSTEM_EE_NOT_APPLIED_JSON, SYSTEM_EE_JSON]);
    client.simulate.mockResolvedValue(SIMULATED);
    const { user } = renderPage('et');

    await user.click(await screen.findByRole('button', { name: 'Rakenda pakett' }));
    await user.click(within(await screen.findByRole('region', { name: 'Uuenduse eelvaade' })).getByRole('button', { name: 'Rakenda' }));

    expect(await screen.findByText('Pakett EE on nüüd versioonil 11.')).toBeInTheDocument();
    expect(cells(row(screen.getByRole('table', { name: 'Riigipaketid' }), 'EE'))[3]).toBe('Ajakohane');
  });
});

// ---- SM43 a failed read ---------------------------------------------------------------------------------------------------

describe('SM43 a failed read', () => {
  it('says the system information could not be loaded', async () => {
    const client = given(SYSTEM_EE_JSON);
    client.getSystemModules.mockRejectedValue(new Error('500'));
    renderPage();

    expect(await screen.findByText('Could not load the system information.')).toBeInTheDocument();
    expect(screen.queryByRole('table')).not.toBeInTheDocument();
  });

  it('in Estonian', async () => {
    const client = given(SYSTEM_EE_JSON);
    client.getSystemModules.mockRejectedValue(new Error('500'));
    renderPage('et');

    expect(await screen.findByText('Süsteemi andmeid ei õnnestunud laadida.')).toBeInTheDocument();
  });
});
