import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { Company } from '../api/client';
import type { SystemClient, SystemModules } from '../api/system';
import type { AuthUser } from '../auth/auth';
import type { Locale } from '../contracts/types';
import type { Session } from '../shell/session';
import { fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { systemAnswer } from '../test/systemFixtures';
import { SystemModulesPage } from './SystemModulesPage';

// docs/specs/rule-bindings.md §6 and RB83 (#549): Setup → System and modules shows a "Decision rules" table under the
// extension points: the rule, its module, who answers it (the built-in rule or the bound provider's title, or an error
// badge when the bound provider is not installed) and the other providers. "Change" opens the generated form of
// rule-binding.set with the slot prefilled and a choice of built-in and the providers; it is shown only when permitted
// (never for an agent), and the form simulates before it commits.

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('../shell/session', () => ({ useSession: () => session.value }));

const realCatalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));

const DEMO: Company = { id: 'demo', name: 'Demo OÜ', registrationNumber: '12345678', baseCurrency: 'EUR', timeZone: 'Europe/Tallinn' };

const t = (en: string, et: string) => ({ en, et });

const PROVIDERS = [
  { name: 'toy.loyalty', module: 'toy.loyalty', title: t('Loyalty discount', 'Püsikliendi allahindlus'), description: t('The loyalty percent.', 'Püsikliendi protsent.') },
  { name: 'toy.flat-five', module: 'toy.flat', title: t('Flat 5 %', 'Kindel 5 %'), description: t('Always 5 percent.', 'Alati 5 protsenti.') },
  { name: 'toy.plus-five', module: 'toy.flat', title: t('5 % on top', '5 % peale'), description: t('Five points more.', 'Viis punkti rohkem.') },
];

/** The EE answer with the company's decision rules (§6 SystemCompanyRule). */
function withRule(rule: { provider: string; bindingVersion: number | null; providerMissing: boolean }): SystemModules {
  const raw = systemAnswer({ country: 'EE', ee: 11, eu: 1 });
  const company = {
    ...raw.company!,
    rules: [
      {
        slot: 'toy.discount',
        module: 'toy.pricing',
        title: t('Customer discount', 'Kliendi allahindlus'),
        description: t('The discount a quote gives the customer.', 'Allahindlus, mille pakkumine kliendile annab.'),
        provider: rule.provider,
        bindingVersion: rule.bindingVersion,
        providerMissing: rule.providerMissing,
        providers: PROVIDERS,
      },
    ],
  };
  return { ...raw, company } as unknown as SystemModules;
}

/** RB80: A bound to toy.flat-five, version 1. */
const BOUND = withRule({ provider: 'toy.flat-five', bindingVersion: 1, providerMissing: false });

/** RB80 (B): no binding. */
const BUILT_IN = withRule({ provider: 'built-in', bindingVersion: null, providerMissing: false });

/** RB81: bound to toy.flat-five, which is not installed. */
const MISSING = withRule({ provider: 'toy.flat-five', bindingVersion: 1, providerMissing: true });

function given(answer: SystemModules, options: { agent?: boolean } = {}) {
  const base = fakeClient();
  const client = Object.assign(base, { getSystemModules: vi.fn<SystemClient['getSystemModules']>(async () => answer) });
  const scopes = ['setup.admin', 'customer.write'];
  auth.user = options.agent
    ? { id: 'g-1', name: 'Agent G', email: 'agent@dev', tenant: 'dev', scopes, accessToken: 'dev:agent' }
    : { id: 'p-1', name: 'Dev Admin', email: 'admin@dev', tenant: 'dev', scopes, accessToken: 'dev:admin@dev' };
  session.value = {
    client,
    catalog: realCatalog,
    views: [],
    companies: [DEMO],
    company: DEMO,
    switchCompany: () => {},
    commandLabel: (name) => realCatalog.commands.find((c) => c.name === name)?.label.en ?? name,
    userScopes: scopes,
    // Decision 9: never true for an agent.
    permitted: (name) => !(options.agent && name === 'rule-binding.set'),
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

function cells(row: HTMLElement): string[] {
  return [...row.querySelectorAll('th, td')].map((cell) => (cell.textContent ?? '').replace(/\s+/g, ' ').trim());
}

function headers(table: HTMLElement): string[] {
  return within(table)
    .getAllByRole('columnheader')
    .map((h) => (h.textContent ?? '').trim());
}

function ruleRow(table: HTMLElement): HTMLElement {
  const rows = within(table).getAllByRole('row').slice(1);
  expect(rows).toHaveLength(1);
  return rows[0]!;
}

describe('RB83 the Decision rules table', () => {
  it('shows the rule, its module, the bound provider and the other providers, under the extension points', async () => {
    given(BOUND);
    renderPage();

    const rules = await screen.findByRole('table', { name: 'Decision rules' });

    expect(headers(rules)).toEqual(['Rule', 'Module', 'Answered by', 'Other providers']);
    const row = cells(ruleRow(rules));
    expect(row[0]).toContain('Customer discount');
    expect(row[1]).toContain('toy.pricing');
    expect(row[2]).toContain('Flat 5 %');
    expect(row[3]).toContain('Loyalty discount');
    expect(row[3]).toContain('5 % on top');
    const points = screen.getByRole('table', { name: 'Extension points' });
    expect(points.compareDocumentPosition(rules) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  });

  it('says Built-in rule when the company has no binding', async () => {
    given(BUILT_IN);
    renderPage();

    const rules = await screen.findByRole('table', { name: 'Decision rules' });

    expect(cells(ruleRow(rules))[2]).toContain('Built-in rule');
  });

  it('RB81 shows an error badge when the bound provider is not installed', async () => {
    given(MISSING);
    renderPage();

    const rules = await screen.findByRole('table', { name: 'Decision rules' });

    expect(cells(ruleRow(rules))[2]).toContain('Provider not installed');
    expect(within(ruleRow(rules)).getByText('Provider not installed')).toBeInTheDocument();
  });

  it('is in Estonian', async () => {
    given(BUILT_IN);
    renderPage('et');

    const rules = await screen.findByRole('table', { name: 'Otsustusreeglid' });

    expect(headers(rules)).toEqual(['Reegel', 'Moodul', 'Otsustaja', 'Muud pakkujad']);
    expect(cells(ruleRow(rules))[0]).toContain('Kliendi allahindlus');
    expect(cells(ruleRow(rules))[2]).toContain('Sisseehitatud reegel');
  });

  it('shows the missing provider badge in Estonian', async () => {
    given(MISSING);
    renderPage('et');

    const rules = await screen.findByRole('table', { name: 'Otsustusreeglid' });

    expect(cells(ruleRow(rules))[2]).toContain('Pakkuja pole paigaldatud');
  });
});

describe('RB83 Change', () => {
  it('is offered to the person and hidden for the agent', async () => {
    given(BOUND);
    const { unmount } = renderPage();
    const rules = await screen.findByRole('table', { name: 'Decision rules' });
    expect(within(rules).getByRole('button', { name: 'Change' })).toBeInTheDocument();
    unmount();

    given(BOUND, { agent: true });
    renderPage();
    const agentRules = await screen.findByRole('table', { name: 'Decision rules' });
    expect(within(agentRules).queryByRole('button', { name: 'Change' })).not.toBeInTheDocument();
  });

  it('opens the form with the slot prefilled and built-in plus the three providers to choose from', async () => {
    given(BOUND);
    renderPage();
    const rules = await screen.findByRole('table', { name: 'Decision rules' });

    fireEvent.click(within(rules).getByRole('button', { name: 'Change' }));

    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByDisplayValue('toy.discount')).toBeInTheDocument();
    const select = within(dialog)
      .getAllByRole('combobox')
      .find((c) => within(c).queryAllByRole('option').length > 0)!;
    const values = within(select)
      .getAllByRole('option')
      .map((o) => (o as HTMLOptionElement).value)
      .filter((v) => v !== '');
    expect(values).toEqual(['built-in', 'toy.loyalty', 'toy.flat-five', 'toy.plus-five']);
  });

  it('simulates the chosen binding before it commits', async () => {
    const client = given(BOUND);
    renderPage();
    const rules = await screen.findByRole('table', { name: 'Decision rules' });
    fireEvent.click(within(rules).getByRole('button', { name: 'Change' }));
    const dialog = await screen.findByRole('dialog');
    const select = within(dialog)
      .getAllByRole('combobox')
      .find((c) => within(c).queryAllByRole('option').length > 0)!;

    fireEvent.change(select, { target: { value: 'toy.loyalty' } });
    fireEvent.click(within(dialog).getByRole('button', { name: /simulate|preview|check/i }));

    await waitFor(() => expect(client.simulate).toHaveBeenCalledTimes(1));
    const [command, payload, company] = client.simulate.mock.calls[0]!;
    expect(command).toBe('rule-binding.set');
    expect(payload).toMatchObject({ slot: 'toy.discount', provider: 'toy.loyalty' });
    expect(company).toBe('demo');
    expect(client.execute).not.toHaveBeenCalled();
  });
});
