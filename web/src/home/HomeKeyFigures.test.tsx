import { act, getDefaultNormalizer, screen, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router';
import { parseJsonExact } from '../api/adapt';
import type { Company, QueueItem } from '../api/client';
import { KeyFiguresRequestError, type KeyFigures, type KeyFiguresClient } from '../api/keyFigures';
import type { Locale } from '../contracts/types';
import type { Session } from '../shell/session';
import { HomePage } from '../shell/pages';
import { contractCatalog, deferred, fakeClient } from '../test/fixtures';
import {
  KEY_FIGURES_ATTENTION_JSON,
  KEY_FIGURES_EMPTY_JSON,
  KEY_FIGURES_FULL_JSON,
  KEY_FIGURES_NARROW_JSON,
  KEY_FIGURES_PACK_UPDATES_JSON,
} from '../test/keyFiguresFixtures';
import { renderIn } from '../test/render';

// docs/specs/home-key-figures.md §7, HK80–HK92 (#403): the home page shows the key figures panel above the queue —
// cards with a big figure, a short secondary line and a link — in English and Estonian, with empty, zero, loading and
// error states. The answers are the server's JSON for HK10–HK18 (HK40, HK21), read with parseJsonExact as the client
// reads them. The page computes no amount: every amount is the server's text, padded to 2 decimals.

const session: { value: Session | null } = { value: null };

vi.mock('../shell/session', () => ({ useSession: () => session.value }));
vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: null }) }));

const DEMO: Company = { id: 'demo', name: 'Demo OÜ', baseCurrency: 'EUR', timeZone: 'Europe/Tallinn' };
const NAIDIS: Company = { id: 'naidis', name: 'Näidis Teenused OÜ', baseCurrency: 'EUR', timeZone: 'Europe/Tallinn' };

const answer = (json: string) => parseJsonExact(json) as KeyFigures;

const QUEUE: QueueItem[] = [
  { id: 'q-1', title: 'Proposal: create customer Saare Kala OÜ', actor: { kind: 'agent', name: 'Intake' }, createdAt: '2026-11-05T08:12:00Z', status: 'waiting' },
];

function clientWith(keyFigures: KeyFiguresClient['keyFigures'], queue: QueueItem[] = []) {
  const base = fakeClient();
  base.listQueue.mockImplementation(async () => queue);
  return Object.assign(base, { keyFigures: vi.fn<KeyFiguresClient['keyFigures']>(keyFigures) });
}

type FakeClient = ReturnType<typeof clientWith>;

function given(client: FakeClient, company: Company = DEMO) {
  session.value = {
    client,
    catalog: contractCatalog,
    views: [],
    companies: [DEMO, NAIDIS],
    company,
    switchCompany: () => {},
    commandLabel: (name) => name,
  };
}

function renderHome(locale: Locale = 'en') {
  return renderIn(
    <MemoryRouter initialEntries={['/']}>
      <Routes>
        <Route path="/" element={<HomePage />} />
      </Routes>
    </MemoryRouter>,
    locale,
  );
}

// The panel once its cards are shown: the region can be in the page before the answer is (it says it is loading), so
// waiting for the region alone and then reading the cards at once races the render (#568).
const region = async (name = 'Key figures') => {
  const panel = await screen.findByRole('region', { name });
  await within(panel).findAllByRole('article');
  return panel;
};

const card = (panel: HTMLElement, name: string) => within(panel).getByRole('article', { name });

const href = (element: HTMLElement) => element.getAttribute('href');

describe('HK80 the panel above the queue', () => {
  it('asks once for the company, without a date, and shows the cards in order before the queue', async () => {
    const client = clientWith(async () => answer(KEY_FIGURES_FULL_JSON), QUEUE);
    given(client);
    renderHome();

    const panel = await region();

    expect(client.keyFigures).toHaveBeenCalledTimes(1);
    expect(client.keyFigures.mock.calls[0]![0]).toBe('demo');
    expect(client.keyFigures.mock.calls[0]![1]?.asOf).toBeUndefined();
    expect(within(panel).getByRole('heading', { level: 2, name: 'Key figures' })).toBeInTheDocument();
    expect(within(panel).getAllByRole('article').map((a) => within(a).getAllByRole('heading')[0]!.textContent?.trim())).toEqual([
      'Money',
      'Receivables',
      'Payables',
      'Balance sheet',
      'Profit',
      'VAT',
      'Waiting for you',
    ]);

    // The queue follows the panel and keeps its own anchor for the approvals link.
    const queueItem = await screen.findByRole('cell', { name: /Proposal: create customer/ });
    expect(panel.compareDocumentPosition(queueItem) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(document.getElementById('queue')).not.toBeNull();
    expect(panel.compareDocumentPosition(document.getElementById('queue')!) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  });
});

describe('HK81 money', () => {
  it('shows the total, the uncleared entries and every bank and cash account with its link', async () => {
    given(clientWith(async () => answer(KEY_FIGURES_FULL_JSON)));
    renderHome();
    const money = card(await region(), 'Money');

    expect(within(money).getByText('8,390.50 EUR')).toBeInTheDocument();
    expect(within(money).getByText('3 bank entries to match')).toBeInTheDocument();
    expect(href(within(money).getByRole('link', { name: 'Money' }))).toBe('/views/bank-account.list');

    const lhv = within(money).getByRole('link', { name: /LHV-EUR/ });
    expect(href(lhv)).toBe('/records/company-bank-account/LHV-EUR');
    const lhvRow = lhv.closest('li')!;
    expect(lhvRow.textContent).toContain('4,800.00');
    expect(lhvRow.textContent).toContain('Statement 4,797.50, difference -2.50');

    const usdRow = within(money).getByRole('link', { name: /LHV-USD/ }).closest('li')!;
    expect(usdRow.textContent).toContain('920.00');
    expect(usdRow.textContent).toContain('Statement 1,000.00 USD');
    expect(usdRow.textContent).not.toContain('difference');

    expect(href(within(money).getByRole('link', { name: /10111 Kassa/ }))).toBe('/records/account/10111');
    expect(within(money).getByRole('link', { name: /10111 Kassa/ }).closest('li')!.textContent).toContain('170.50');
    expect(href(within(money).getByRole('link', { name: /10124 Maakleri raha/ }))).toBe('/records/account/10124');
    expect(within(money).getByRole('link', { name: /10124 Maakleri raha/ }).closest('li')!.textContent).toContain('2,500.00');
  });
});

describe('HK82 receivables and payables', () => {
  it('shows what is open, overdue and due this week, linking the aged reports', async () => {
    given(clientWith(async () => answer(KEY_FIGURES_FULL_JSON)));
    renderHome();
    const panel = await region();
    const receivables = card(panel, 'Receivables');
    const payables = card(panel, 'Payables');

    expect(within(receivables).getByText('670.08 EUR')).toBeInTheDocument();
    expect(within(receivables).getByText('184.00 overdue (1 invoice), oldest 18 days')).toBeInTheDocument();
    expect(within(receivables).getByText('238.08 due in 7 days')).toBeInTheDocument();
    expect(href(within(receivables).getByRole('link', { name: 'Receivables' }))).toBe('/reports/aged/receivables?asOf=2026-12-03');
    expect(within(receivables).queryByRole('status')).toBeNull();

    expect(within(payables).getByText('1,400.00 EUR')).toBeInTheDocument();
    expect(within(payables).getByText('600.00 overdue (1 invoice), oldest 18 days')).toBeInTheDocument();
    expect(within(payables).getByText('300.00 due in 7 days')).toBeInTheDocument();
    expect(href(within(payables).getByRole('link', { name: 'Payables' }))).toBe('/reports/aged/payables?asOf=2026-12-03');
  });

  it('says when the open items differ from the ledger', async () => {
    given(clientWith(async () => answer(KEY_FIGURES_ATTENTION_JSON)));
    renderHome();
    const receivables = card(await region(), 'Receivables');

    expect(within(receivables).getByRole('status')).toHaveTextContent('Differs from the ledger by 50.00');
  });
});

describe('HK83 balance sheet and profit', () => {
  it('shows assets, liabilities and equity with the result, linking the balance sheet', async () => {
    given(clientWith(async () => answer(KEY_FIGURES_FULL_JSON)));
    renderHome();
    const sheet = card(await region(), 'Balance sheet');

    const text = sheet.textContent ?? '';
    expect(text).toMatch(/Assets\s*24,510\.58/);
    expect(text).toMatch(/Liabilities\s*1,578\.08/);
    expect(text).toMatch(/Equity\s*22,932\.50/);
    expect(text).toContain('incl. result 4,392.00');
    expect(href(within(sheet).getByRole('link', { name: 'Balance sheet' }))).toBe('/reports/run/BS?to=2026-12-03');
  });

  it('shows this month and the year to date next to last year, each linking its income statement', async () => {
    given(clientWith(async () => answer(KEY_FIGURES_FULL_JSON)));
    renderHome();
    const profit = card(await region(), 'Profit');

    const month = within(profit).getByRole('link', { name: 'This month' });
    const ytd = within(profit).getByRole('link', { name: 'Year to date' });
    expect(href(month)).toBe('/reports/run/IS?from=2026-12-01&to=2026-12-03');
    expect(href(ytd)).toBe('/reports/run/IS?from=2026-01-01&to=2026-12-03');

    const monthBlock = month.closest('li')!;
    expect(monthBlock.textContent).toContain('-300.00');
    expect(monthBlock.textContent).toContain('Revenue 200.00, expenses 500.00');
    expect(monthBlock.textContent).toContain('Last year 1,000.00');
    const ytdBlock = ytd.closest('li')!;
    expect(ytdBlock.textContent).toContain('-1,308.00');
    expect(ytdBlock.textContent).toContain('Last year 6,000.00');
  });
});

describe('HK84 VAT', () => {
  it('shows the period to file next, what to pay and when, linking the period', async () => {
    given(clientWith(async () => answer(KEY_FIGURES_FULL_JSON)));
    renderHome();
    const vat = card(await region(), 'VAT');

    expect(vat.textContent).toContain('KMD 2026-11-01 – 2026-11-30');
    expect(within(vat).getByText('130.08 EUR')).toBeInTheDocument();
    expect(vat.textContent).toContain('to pay');
    expect(vat.textContent).toContain('Due 2026-12-20');
    expect(href(within(vat).getByRole('link', { name: 'VAT' }))).toBe('/vat-returns/KMD/2026-11-01');
    expect(within(vat).queryByRole('status')).toBeNull();
  });

  it('shows a refund as its absolute amount to reclaim, and says when it is overdue', async () => {
    given(clientWith(async () => answer(KEY_FIGURES_ATTENTION_JSON)));
    renderHome();
    const vat = card(await region(), 'VAT');

    expect(within(vat).getByText('216.00 EUR')).toBeInTheDocument();
    expect(vat.textContent).toContain('to reclaim');
    expect(vat.textContent).not.toContain('to pay');
    expect(within(vat).getByRole('status')).toHaveTextContent('Overdue');
  });
});

describe('HK85 waiting for you', () => {
  it('lists only items with a count, each a link with its label and count', async () => {
    given(clientWith(async () => answer(KEY_FIGURES_FULL_JSON)));
    renderHome();
    const work = card(await region(), 'Waiting for you');

    const links = within(work).getAllByRole('link').filter((a) => a.textContent !== 'Waiting for you');
    expect(links.map((a) => [a.textContent?.replace(/\s+/g, ' ').trim(), href(a)])).toEqual([
      ['Bank entries to match 2', '/views/bank-entry.list?status=unmatched'],
      ['Bank proposals to confirm 1', '/views/bank-proposal.list'],
    ]);
    expect(work.textContent).not.toContain('Waiting for approval');
  });

  it('shows 100+ when there are more, and links approvals to the queue below', async () => {
    given(clientWith(async () => answer(KEY_FIGURES_ATTENTION_JSON)));
    renderHome();
    const work = card(await region(), 'Waiting for you');

    expect(href(within(work).getByRole('link', { name: /Waiting for approval\s*2/ }))).toBe('#queue');
    expect(within(work).getByRole('link', { name: /Bank entries to match\s*100\+/ })).toBeInTheDocument();
    expect(within(work).queryByRole('link', { name: /Bank proposals to confirm/ })).toBeNull();
  });

  it('says nothing is waiting when every count is 0', async () => {
    given(clientWith(async () => answer(KEY_FIGURES_EMPTY_JSON)));
    renderHome();
    const work = card(await region(), 'Waiting for you');

    expect(work.textContent).toContain('Nothing is waiting.');
  });
});

describe('HK86 sections the person may not read', () => {
  it('without reporting.read shows only the work card, with no error', async () => {
    given(clientWith(async () => answer(KEY_FIGURES_NARROW_JSON)));
    renderHome();
    const panel = await region();

    expect(within(panel).getAllByRole('article').map((a) => within(a).getAllByRole('heading')[0]!.textContent?.trim())).toEqual(['Waiting for you']);
    expect(panel.textContent).not.toContain('8,390.50');
    expect(screen.queryByRole('alert')).toBeNull();
  });
});

describe('HK87 zero and empty', () => {
  it('shows zeros and plain words, never an empty card or a last-year line without last year', async () => {
    given(clientWith(async () => answer(KEY_FIGURES_EMPTY_JSON)));
    renderHome();
    const panel = await region();
    const money = card(panel, 'Money');

    expect(within(money).getByText('0.00 EUR')).toBeInTheDocument();
    expect(money.textContent).toContain('No bank or cash accounts yet');
    expect(card(panel, 'Receivables').textContent).toContain('Nothing open');
    expect(card(panel, 'Payables').textContent).toContain('Nothing open');
    expect(card(panel, 'Profit').textContent).toContain('0.00');
    expect(card(panel, 'Profit').textContent).not.toContain('Last year');
    expect(within(card(panel, 'VAT')).getByText('0.00 EUR')).toBeInTheDocument();
  });
});

describe('HK88 loading', () => {
  it('says the figures are loading while the queue shows on its own', async () => {
    const pending = deferred<KeyFigures>();
    const client = clientWith(() => pending.promise, QUEUE);
    given(client);
    renderHome();

    const loading = (await screen.findByText(/Loading key figures…/)).closest('[role="status"]');
    expect(loading).not.toBeNull();
    expect(loading).toHaveAttribute('aria-busy', 'true');
    expect(await screen.findByRole('cell', { name: /Proposal: create customer/ })).toBeInTheDocument();

    await act(async () => pending.resolve(answer(KEY_FIGURES_FULL_JSON)));
    expect(await screen.findByText('8,390.50 EUR')).toBeInTheDocument();
    expect(screen.queryByText(/Loading key figures…/)).toBeNull();
  });
});

describe('HK89 errors', () => {
  it('says the figures could not be loaded and asks again on Try again; the queue still shows', async () => {
    let calls = 0;
    const client = clientWith(async () => {
      calls += 1;
      if (calls === 1) throw new Error('network');
      return answer(KEY_FIGURES_FULL_JSON);
    }, QUEUE);
    given(client);
    const { user } = renderHome();

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Key figures could not be loaded.');
    expect(screen.getByRole('cell', { name: /Proposal: create customer/ })).toBeInTheDocument();

    await user.click(within(alert).getByRole('button', { name: 'Try again' }));

    expect(await screen.findByText('8,390.50 EUR')).toBeInTheDocument();
    expect(client.keyFigures).toHaveBeenCalledTimes(2);
    expect(screen.queryByText('Key figures could not be loaded.')).toBeNull();
  });

  it('shows no panel at all on a 403', async () => {
    const client = clientWith(async () => {
      throw new KeyFiguresRequestError('Forbidden', 403, [{ code: 'auth.no-membership', message: 'No membership.', field: null, rule: null }]);
    }, QUEUE);
    given(client);
    renderHome();

    expect(await screen.findByRole('cell', { name: /Proposal: create customer/ })).toBeInTheDocument();
    await act(async () => {});
    expect(screen.queryByRole('region', { name: 'Key figures' })).toBeNull();
    expect(screen.queryByRole('alert')).toBeNull();
  });
});

describe('HK90 Estonian', () => {
  it('reads every heading and line in Estonian with Estonian number formatting', async () => {
    given(clientWith(async () => answer(KEY_FIGURES_FULL_JSON)));
    renderHome('et');
    const panel = await region('Põhinäitajad');

    expect(within(panel).getAllByRole('article').map((a) => within(a).getAllByRole('heading')[0]!.textContent?.trim())).toEqual([
      'Raha',
      'Nõuded',
      'Võlad',
      'Bilanss',
      'Kasum',
      'Käibemaks',
      'Sind ootab',
    ]);
    // The default normalizer turns the no-break space into a plain one; keep it, so this proves the NBSP grouping.
    expect(
      within(card(panel, 'Raha')).getByText('8\u00a0390,50 EUR', {
        normalizer: getDefaultNormalizer({ collapseWhitespace: false, trim: true }),
      }),
    ).toBeInTheDocument();
    expect(card(panel, 'Raha').textContent).toContain('3 sobitamata pangakannet');
    expect(card(panel, 'Nõuded').textContent).toContain('184,00 üle tähtaja (1 arve), vanim 18 päeva');
    expect(card(panel, 'Nõuded').textContent).toContain('238,08 tasumisele 7 päeva jooksul');
    expect(card(panel, 'Kasum').textContent).toContain('-300,00');
    expect(card(panel, 'Kasum').textContent).toContain('Eelmine aasta 1 000,00');
    expect(card(panel, 'Käibemaks').textContent).toContain('tasuda');
    expect(card(panel, 'Käibemaks').textContent).toContain('KMD 01.11.2026 – 30.11.2026');
    expect(card(panel, 'Käibemaks').textContent).toContain('Tähtaeg 20.12.2026');
    expect(within(card(panel, 'Sind ootab')).getByRole('link', { name: /Sobitamata pangakanded\s*2/ })).toBeInTheDocument();
  });
});

describe('HK92 company switch', () => {
  it('asks again for the new company and never shows the old company\'s figures for it', async () => {
    const naidis = deferred<KeyFigures>();
    const client = clientWith(async (companyId) => (companyId === 'demo' ? answer(KEY_FIGURES_FULL_JSON) : naidis.promise));
    given(client);
    const { rerender } = renderHome();
    expect(await screen.findByText('8,390.50 EUR')).toBeInTheDocument();

    given(client, NAIDIS);
    rerender(
      <MemoryRouter initialEntries={['/']}>
        <Routes>
          <Route path="/" element={<HomePage />} />
        </Routes>
      </MemoryRouter>,
    );

    await vi.waitFor(() => expect(client.keyFigures.mock.calls.map((c) => c[0])).toEqual(['demo', 'naidis']));
    expect(screen.queryByText('8,390.50 EUR')).toBeNull();

    await act(async () => naidis.resolve(answer(KEY_FIGURES_EMPTY_JSON)));
    expect(await screen.findByText('No bank or cash accounts yet')).toBeInTheDocument();
  });
});

// docs/specs/auto-pack-updates.md §7, AP67 (#505): the work item pack-updates links to the System modules page.
describe('AP67 country pack updates', () => {
  it('the admin sees Country pack updates 1 linking to the System modules page, after the other items', async () => {
    given(clientWith(async () => answer(KEY_FIGURES_PACK_UPDATES_JSON)));
    renderHome();
    const work = card(await region(), 'Waiting for you');

    const links = within(work).getAllByRole('link').filter((a) => a.textContent !== 'Waiting for you');
    expect(links.map((a) => [a.textContent?.replace(/\s+/g, ' ').trim(), href(a)])).toEqual([
      ['Bank entries to match 2', '/views/bank-entry.list?status=unmatched'],
      ['Bank proposals to confirm 1', '/views/bank-proposal.list'],
      ['Country pack updates 1', '/setup/system'],
    ]);
  });

  it('in Estonian it is Riigipaketi uuendused', async () => {
    given(clientWith(async () => answer(KEY_FIGURES_PACK_UPDATES_JSON)));
    renderHome('et');
    const panel = await region('Põhinäitajad');

    expect(href(within(panel).getByRole('link', { name: /Riigipaketi uuendused\s*1/ }))).toBe('/setup/system');
  });

  it('the accountant, whose answer has no such item, sees none', async () => {
    given(clientWith(async () => answer(KEY_FIGURES_FULL_JSON)));
    renderHome();
    const work = card(await region(), 'Waiting for you');

    expect(within(work).queryByRole('link', { name: /Country pack updates/ })).toBeNull();
  });
});
