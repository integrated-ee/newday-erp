import { screen, waitFor, within } from '@testing-library/react';
import type { AuthUser } from '../auth/auth';
import { ReportRequestError } from '../api/reports';
import type { Session } from '../shell/session';
import { READER_SCOPES, renderReports, reportsClient, sessionWith, userWith } from '../test/reportPages';

// docs/specs/reports-and-navigation-ui.md RN10, RN11 (#365): /reports lists what the company can run, from the server's
// catalogue, in its order and in the UI language; a person without reporting.read is told so and nothing is asked.

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('../shell/session', () => ({ useSession: () => session.value }));

function given(scopes: readonly string[] = READER_SCOPES) {
  const client = reportsClient();
  auth.user = userWith(scopes);
  session.value = sessionWith(client, scopes);
  return client;
}

const hrefs = (links: HTMLElement[]) => links.map((a) => [a.textContent, a.getAttribute('href')]);

describe('RN10 the Reports page lists the catalogue', () => {
  it('one link per report, in the server order, each to its own page', async () => {
    const client = given();
    renderReports(['/reports']);

    expect(await screen.findByRole('heading', { level: 1, name: 'Reports' })).toBeInTheDocument();
    const list = await screen.findByRole('list', { name: 'Reports' });
    await waitFor(() => expect(within(list).getAllByRole('link')).toHaveLength(8));

    expect(hrefs(within(list).getAllByRole('link'))).toEqual([
      ['Trial balance', '/reports/run/TB'],
      ['Balance sheet', '/reports/run/BS'],
      ['Income statement', '/reports/run/IS'],
      ['G/L detail', '/reports/gl-detail'],
      ['Aged receivables', '/reports/aged/receivables'],
      ['Aged payables', '/reports/aged/payables'],
      ['VAT reconciliation', '/reports/vat-reconciliation'],
      ['Profit and loss', '/reports/run/PL'],
    ]);
    expect(client.listReports.mock.calls[0]![0]).toBe('demo');
  });

  it('in Estonian the names are the translations; a report without one keeps its English name', async () => {
    given();
    renderReports(['/reports'], 'et');

    expect(await screen.findByRole('heading', { level: 1, name: 'Aruanded' })).toBeInTheDocument();
    const list = await screen.findByRole('list', { name: 'Aruanded' });
    await waitFor(() => expect(within(list).getAllByRole('link')).toHaveLength(8));

    expect(within(list).getAllByRole('link').map((a) => a.textContent)).toEqual([
      'Proovibilanss',
      'Bilanss',
      'Kasumiaruanne',
      'Pearaamatu kanded',
      'Nõuete vanuseline analüüs',
      'Võlgade vanuseline analüüs',
      'Käibemaksu võrdlus',
      'Profit and loss',
    ]);
  });

  it('a code is encoded in its link', async () => {
    const client = given();
    client.listReports.mockResolvedValue([{ kind: 'statement', code: 'P&L 2', name: 'Odd', translations: [], parameters: 'period' }]);
    renderReports(['/reports']);

    const link = await screen.findByRole('link', { name: 'Odd' });

    expect(link).toHaveAttribute('href', '/reports/run/P%26L%202');
  });
});

describe('RN11 without reporting.read', () => {
  it('nothing is asked and the page says the person may not read reports', async () => {
    const client = given(['customer.write', 'sales.post']);
    renderReports(['/reports']);

    expect(await screen.findByText('You do not have permission to read reports.')).toBeInTheDocument();
    expect(client.listReports).not.toHaveBeenCalled();
    expect(screen.queryByRole('link', { name: 'Trial balance' })).not.toBeInTheDocument();
  });

  it('the same on a report page, in Estonian', async () => {
    const client = given(['customer.write']);
    renderReports(['/reports/run/TB?from=2026-03-01&to=2026-03-31'], 'et');

    expect(await screen.findByText('Sul pole õigust aruandeid vaadata.')).toBeInTheDocument();
    expect(client.runReport).not.toHaveBeenCalled();
  });

  it('a 403 from the server shows the same text, not an error dump', async () => {
    const client = given();
    client.listReports.mockRejectedValue(new ReportRequestError('Forbidden', 403, [{ code: 'auth.missing-scope', message: 'Reading reports needs the scope reporting.read.', rule: 'reporting.read' }]));
    renderReports(['/reports']);

    expect(await screen.findByText('You do not have permission to read reports.')).toBeInTheDocument();
    expect(screen.queryByText(/auth\.missing-scope/)).not.toBeInTheDocument();
  });
});
