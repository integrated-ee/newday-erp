import { screen, within } from '@testing-library/react';
import { VatReturnsRequestError } from '../api/vatReturns';
import type { AuthUser } from '../auth/auth';
import type { Session } from '../shell/session';
import { UNAVAILABLE, unavailableServer } from '../test/unavailableServer';
import { FILER_SCOPES, renderVat, rowTexts, sessionWith, userWith, vatClient } from '../test/vatReturnPages';

// docs/specs/vat-returns-web.md VR50, VR51 (#373): the tax periods to file at /vat-returns, in the server's order, each
// linking to its period; due dates and where each stands; nothing is asked without reporting.read.

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('../shell/session', () => ({ useSession: () => session.value }));

function given(scopes: readonly string[] = FILER_SCOPES) {
  const client = vatClient();
  auth.user = userWith(scopes);
  session.value = sessionWith(client, scopes);
  return client;
}

describe('VR50 the tax periods', () => {
  it('asks once and lists the periods in the server order with columns Return, Period, Due date, Status', async () => {
    const client = given();
    renderVat(['/vat-returns']);

    const table = await screen.findByRole('table', { name: 'VAT returns' });

    expect(screen.getByRole('heading', { level: 1, name: 'VAT returns' })).toBeInTheDocument();
    expect(client.listTaxPeriods).toHaveBeenCalledTimes(1);
    expect(client.listTaxPeriods.mock.calls[0]![0]).toBe('demo');
    expect(within(table).getAllByRole('columnheader').map((h) => h.textContent?.trim())).toEqual(['Return', 'Period', 'Due date', 'Status']);
    const links = within(table).getAllByRole('link');
    expect(links.map((a) => [a.textContent?.trim(), a.getAttribute('href')])).toEqual([
      ['2027-01-01 – 2027-01-31', '/vat-returns/KMD/2027-01-01'],
      ['2026-12-01 – 2026-12-31', '/vat-returns/KMD/2026-12-01'],
      ['2026-11-01 – 2026-11-30', '/vat-returns/KMD/2026-11-01'],
      ['2026-11-01 – 2026-11-30', '/vat-returns/VD/2026-11-01'],
      ['2026-10-01 – 2026-10-31', '/vat-returns/KMD/2026-10-01'],
    ]);
  });

  it('shows the return code, the due date and the status: open, overdue, filed, amended, waiting, amendment due', async () => {
    given();
    renderVat(['/vat-returns']);
    const table = await screen.findByRole('table', { name: 'VAT returns' });

    const rows = within(table).getAllByRole('row').slice(1).map((r) => rowTexts(r as HTMLTableRowElement));
    expect(rows.map((r) => [r[0], r[2]])).toEqual([
      ['KMD', '2027-02-20'],
      ['KMD', '2027-01-20'],
      ['KMD', '2026-12-20'],
      ['VD', '2026-12-20'],
      ['KMD', '2026-11-20'],
    ]);
    const january = rowTexts(within(table).getAllByRole('row')[1] as HTMLTableRowElement).at(-1)!;
    const december = rowTexts(within(table).getAllByRole('row')[2] as HTMLTableRowElement).at(-1)!;
    const november = rowTexts(within(table).getAllByRole('row')[3] as HTMLTableRowElement).at(-1)!;
    const vdNovember = rowTexts(within(table).getAllByRole('row')[4] as HTMLTableRowElement).at(-1)!;
    const october = rowTexts(within(table).getAllByRole('row')[5] as HTMLTableRowElement).at(-1)!;
    expect(january).toBe('Open');
    expect(december).toContain('Open');
    expect(december).toContain('Overdue');
    expect(november).toContain('Filed');
    expect(november).toContain('Amendment due');
    expect(november).not.toContain('Overdue');
    expect(vdNovember).toBe('Amended');
    expect(october).toContain('Filed');
    expect(october).toContain("Waiting for the tax authority's answer");
  });

  it('is Estonian in Estonian', async () => {
    given();
    renderVat(['/vat-returns'], 'et');

    const table = await screen.findByRole('table', { name: 'Käibemaksudeklaratsioonid' });

    expect(within(table).getAllByRole('columnheader').map((h) => h.textContent?.trim())).toEqual(['Deklaratsioon', 'Periood', 'Tähtaeg', 'Olek']);
    const rows = within(table).getAllByRole('row').slice(1).map((r) => rowTexts(r as HTMLTableRowElement));
    expect(rows[1]![1]).toBe('01.12.2026 – 31.12.2026');
    expect(rows[1]![2]).toBe('20.01.2027');
    expect(rows[1]!.at(-1)).toContain('Esitamata');
    expect(rows[1]!.at(-1)).toContain('Tähtaeg möödas');
    expect(rows[2]!.at(-1)).toContain('Esitatud');
    expect(rows[2]!.at(-1)).toContain('Vajab parandamist');
    expect(rows[3]!.at(-1)).toBe('Parandatud');
    expect(rows[4]!.at(-1)).toContain('Ootab maksuameti vastust');
  });
});

describe('VR51 without reporting.read', () => {
  it('asks nothing and says the person may not read VAT returns', async () => {
    const client = given(['customer.write', 'vat.file']);
    renderVat(['/vat-returns']);

    expect(await screen.findByText('You do not have permission to read VAT returns.')).toBeInTheDocument();
    expect(client.listTaxPeriods).not.toHaveBeenCalled();
    expect(client.getTaxPeriod).not.toHaveBeenCalled();
  });

  it('a period page asks nothing either (Estonian)', async () => {
    const client = given(['customer.write']);
    renderVat(['/vat-returns/KMD/2026-11-01'], 'et');

    expect(await screen.findByText('Sul pole õigust käibemaksudeklaratsioone vaadata.')).toBeInTheDocument();
    expect(client.getTaxPeriod).not.toHaveBeenCalled();
  });

  it('a 403 from the server shows the same text', async () => {
    const client = given();
    client.listTaxPeriods.mockRejectedValue(new VatReturnsRequestError('Forbidden', 403, [{ code: 'auth.missing-scope', message: 'Missing scope.', rule: 'reporting.read' }]));
    renderVat(['/vat-returns']);

    expect(await screen.findByText('You do not have permission to read VAT returns.')).toBeInTheDocument();
    expect(screen.queryByRole('table')).not.toBeInTheDocument();
  });
});

describe('a server that cannot read right now (503 read.not-available, #95)', () => {
  it.each([
    ['/vat-returns', 'en'],
    ['/vat-returns', 'et'],
    ['/vat-returns/KMD/2026-11-01', 'en'],
    ['/vat-returns/KMD/2026-11-01', 'et'],
  ] as const)('%s says so in the UI language (%s)', async (address, locale) => {
    const client = given();
    const server = unavailableServer();
    client.listTaxPeriods.mockImplementation((...args) => server.listTaxPeriods(...args));
    client.getTaxPeriod.mockImplementation((...args) => server.getTaxPeriod(...args));
    renderVat([address], locale);

    expect((await screen.findByRole('alert')).textContent).toBe(UNAVAILABLE[locale]);
    expect(screen.queryByRole('table')).not.toBeInTheDocument();
  });
});
