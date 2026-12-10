import { screen, waitFor } from '@testing-library/react';
import { createMemoryRouter, RouterProvider } from 'react-router';
import type { Company } from '../api/client';
import type { AuthUser } from '../auth/auth';
import { formatDate } from '../format/date';
import { interpolate } from '../i18n';
import { en, et } from '../i18n/messages';
import { contractCatalog, customerCreate, fakeClient, salesPostInvoice } from '../test/fixtures';
import { invoiceMeta, invoiceRecord, salesPostCreditMemo } from '../test/recordFixtures';
import { renderIn } from '../test/render';
import type { ViewDefinition } from '../views/viewDefinition';
import { CommandPage, RecordActionPage, ViewPage } from './pages';
import type { Session } from './session';

// Spec company-time-zone W1–W6 (#225): every "today" in a form is the date in the session company's time zone
// (GET /companies → company.timeZone), whatever zone the browser is in. Only a company without a zone falls back to
// the browser's, and the form then says so. The browser zone is the process TZ; the clock is faked (Date only).

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('./session', () => ({ useSession: () => session.value }));

const invoiceView: ViewDefinition = {
  id: 'sales.invoice',
  version: 1,
  kind: 'form',
  title: { en: 'New sales invoice', et: 'Uus müügiarve' },
  command: 'sales.post-invoice',
  defaults: { postingDate: '$today' },
};

const tallinn: Company = { id: 'c1', name: 'Demo OÜ', baseCurrency: 'EUR', timeZone: 'Europe/Tallinn' };
const noZone: Company = { id: 'c1', name: 'Demo OÜ', baseCurrency: 'EUR', timeZone: null };

const browserZone = process.env.TZ;

/** The browser is in `zone` and the clock says `instant` (UTC). */
function at(instant: string, zone: string) {
  process.env.TZ = zone;
  // Precondition: the test machine really is in that zone now, or the test proves nothing.
  expect(Intl.DateTimeFormat().resolvedOptions().timeZone).toBe(zone);
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(new Date(instant));
}

afterEach(() => {
  vi.useRealTimers();
  if (browserZone === undefined) delete process.env.TZ;
  else process.env.TZ = browserZone;
});

function given(company: Company, path: string, options: { views?: ViewDefinition[]; locale?: 'en' | 'et' } = {}) {
  const client = fakeClient();
  client.getRecord.mockResolvedValue(invoiceRecord);
  auth.user = { id: 'u1', name: 'Dev', email: 'dev@dev', tenant: 'dev', scopes: [], accessToken: 'dev:dev@dev' };
  session.value = {
    client,
    catalog: { ...contractCatalog, commands: [customerCreate, salesPostInvoice, salesPostCreditMemo], records: [invoiceMeta] },
    views: options.views ?? [],
    companies: [company],
    company,
    switchCompany: () => {},
    commandLabel: (name) => name,
  };
  const router = createMemoryRouter(
    [
      { path: '/commands/:name', element: <CommandPage /> },
      { path: '/views/:id', element: <ViewPage /> },
      { path: '/records/:entity/:id/do/:command', element: <RecordActionPage /> },
    ],
    { initialEntries: [path] },
  );
  const utils = renderIn(<RouterProvider router={router} />, options.locale ?? 'en');
  return { client, ...utils };
}

const postingDate = () => screen.getByLabelText(/^(Posting date|Kande kuupäev)/);

async function typeToday(user: ReturnType<typeof given>['user']) {
  const input = postingDate();
  await user.clear(input);
  await user.type(input, 't');
  await user.tab();
  return input;
}

describe('W1–W2: t is today in the company\'s zone, not the browser\'s (#225)', () => {
  it('W1: at 23:30 UTC on 9 Nov a Tallinn company gets 10 Nov while the browser is in Los Angeles (8 Nov, 15:30)', async () => {
    at('2026-11-09T23:30:00Z', 'America/Los_Angeles');
    const { user } = given(tallinn, '/commands/sales.post-invoice');

    const input = await typeToday(user);

    expect(input).toHaveValue(formatDate('2026-11-10', 'en'));
  });

  it('W1: the same in Estonian shows 10.11.2026', async () => {
    at('2026-11-09T23:30:00Z', 'America/Los_Angeles');
    const { user } = given(tallinn, '/commands/sales.post-invoice', { locale: 'et' });

    const input = await typeToday(user);

    expect(input).toHaveValue('10.11.2026');
  });

  it('W2: at 21:30 UTC on 9 Nov (23:30 in Tallinn) the browser in Auckland is already on 10 Nov, but t is 9 Nov', async () => {
    at('2026-11-09T21:30:00Z', 'Pacific/Auckland');
    const { user } = given(tallinn, '/commands/sales.post-invoice');

    const input = await typeToday(user);

    expect(input).toHaveValue(formatDate('2026-11-09', 'en'));
  });

  it('W1: +1 counts from the company\'s today', async () => {
    at('2026-11-09T23:30:00Z', 'America/Los_Angeles');
    const { user } = given(tallinn, '/commands/sales.post-invoice');
    const input = postingDate();

    await user.type(input, '+1');
    await user.tab();

    expect(input).toHaveValue(formatDate('2026-11-11', 'en'));
  });
});

describe('W3, W6: defaults that say today use the company\'s zone (#225)', () => {
  it('W3: the designed invoice form opens with Posting date 10 Nov at 23:30 UTC on 9 Nov in Tallinn', async () => {
    at('2026-11-09T23:30:00Z', 'America/Los_Angeles');
    given(tallinn, '/views/sales.invoice', { views: [invoiceView] });

    expect(await screen.findByLabelText(/^Posting date/)).toHaveValue(formatDate('2026-11-10', 'en'));
  });

  it('W3: with the browser ahead of the company, the default is still the company\'s day', async () => {
    at('2026-11-09T21:30:00Z', 'Pacific/Auckland');
    given(tallinn, '/views/sales.invoice', { views: [invoiceView] });

    expect(await screen.findByLabelText(/^Posting date/)).toHaveValue(formatDate('2026-11-09', 'en'));
  });

  it('W6: a record action that prefills $today (Credit on an invoice) uses the company\'s today', async () => {
    at('2026-11-09T23:30:00Z', 'America/Los_Angeles');
    const { client } = given(tallinn, '/records/sales-invoice/SI-1/do/sales.post-credit-memo');

    await waitFor(() => expect(client.getRecord).toHaveBeenCalled());
    expect(await screen.findByLabelText(/^Posting date/)).toHaveValue(formatDate('2026-11-10', 'en'));
  });
});

describe('W4–W5: without a company zone, the browser\'s, and the form says so (#225)', () => {
  it('W4: t is the browser\'s date and a note names the browser\'s zone', async () => {
    at('2026-11-09T23:30:00Z', 'America/Los_Angeles');
    const { user } = given(noZone, '/commands/sales.post-invoice');

    const input = await typeToday(user);

    expect(input).toHaveValue(formatDate('2026-11-09', 'en'));
    const note = screen.getByRole('note');
    expect(note).toHaveTextContent(interpolate(en['form.timeZoneFallback'], { zone: 'America/Los_Angeles' }));
  });

  it('W4: in Estonian the note is the Estonian text', async () => {
    at('2026-11-09T23:30:00Z', 'Europe/Helsinki');
    given(noZone, '/commands/sales.post-invoice', { locale: 'et' });

    expect(await screen.findByRole('note')).toHaveTextContent(interpolate(et['form.timeZoneFallback'], { zone: 'Europe/Helsinki' }));
  });

  it('W4: a company whose metadata has no timeZone at all (an older server) is treated the same', async () => {
    at('2026-11-09T23:30:00Z', 'America/Los_Angeles');
    const { timeZone: _none, ...older } = noZone;
    given(older, '/commands/sales.post-invoice');

    expect(await screen.findByRole('note')).toHaveTextContent('America/Los_Angeles');
  });

  it('W7: a company zone the browser does not know falls back to the browser date, visibly', async () => {
    // Coordinator decision 4 after review: an IANA id the browser's Intl lacks (or a bad one) must not silently give
    // the browser's date; the note shows, naming the browser's zone, exactly as for a company without a zone.
    at('2026-11-09T23:30:00Z', 'America/Los_Angeles');
    const unknown: Company = { id: 'c1', name: 'Demo OÜ', baseCurrency: 'EUR', timeZone: 'Mars/Olympus' };
    const { user } = given(unknown, '/commands/sales.post-invoice');

    const input = await typeToday(user);

    expect(input).toHaveValue(formatDate('2026-11-09', 'en'));
    expect(screen.getByRole('note')).toHaveTextContent(interpolate(en['form.timeZoneFallback'], { zone: 'America/Los_Angeles' }));
  });

  it('W7: also for a designed view $today default', async () => {
    at('2026-11-09T23:30:00Z', 'Pacific/Auckland');
    const unknown: Company = { id: 'c1', name: 'Demo OÜ', baseCurrency: 'EUR', timeZone: 'Mars/Olympus' };
    given(unknown, '/views/sales.invoice', { views: [invoiceView] });

    expect(await screen.findByLabelText(/^Posting date/)).toHaveValue(formatDate('2026-11-10', 'en'));
    expect(screen.getByRole('note')).toHaveTextContent('Pacific/Auckland');
  });

  it('W5: a company with a zone shows no such note', async () => {
    at('2026-11-09T23:30:00Z', 'America/Los_Angeles');
    given(tallinn, '/commands/sales.post-invoice');

    await screen.findByLabelText(/^Posting date/);
    expect(screen.queryByRole('note')).not.toBeInTheDocument();
    expect(screen.queryByText(/browser/i)).not.toBeInTheDocument();
  });

  it('W5: a form without a date field shows no note even without a company zone', async () => {
    at('2026-11-09T23:30:00Z', 'America/Los_Angeles');
    given(noZone, '/commands/customer.create');

    await screen.findByRole('button', { name: customerCreate.label.en });
    expect(screen.queryByRole('note')).not.toBeInTheDocument();
  });
});
