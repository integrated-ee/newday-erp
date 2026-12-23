import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { MemoryRouter, Route, Routes, useLocation, useNavigate } from 'react-router';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { Company } from '../api/client';
import {
  adaptAgedReport,
  adaptCellExplanation,
  adaptGlDetailPage,
  adaptReportCatalog,
  adaptReportResult,
  ReportRequestError,
  type ReportsClient,
} from '../api/reports';
import type { AuthUser } from '../auth/auth';
import type { Locale } from '../contracts/types';
import { commandLabelIn } from '../i18n/serverText';
import { AgedReportPage, GlDetailReportPage, ReportsPage, StatementReportPage } from '../reports/pages';
import type { Session } from '../shell/session';
import { fakeClient } from './fixtures';
import {
  AGED_PAYABLES_JSON,
  AGED_RECEIVABLES_JSON,
  BS_APRIL_JSON,
  CATALOG_JSON,
  EXPLAIN_1200_CLOSING_JSON,
  GL_MARCH_APRIL_JSON,
  IS_APRIL_JSON,
  TB_MARCH_JSON,
} from './reportFixtures';
import { renderIn } from './render';

/*
 * Shared setup of the report page tests (docs/specs/reports-and-navigation-ui.md sections 2-5, #365). Each test file
 * mocks `../shell/session` and `../auth/AuthProvider` with the holders below (vi.mock is per file).
 */

/** The generated UI metadata: records (customer, vendor, account, open-item) and the localized error messages. */
export const realCatalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));

export const DEMO: Company = { id: 'demo', name: 'Demo OÜ', baseCurrency: 'EUR', timeZone: 'Europe/Tallinn' };

export const READER_SCOPES = ['customer.write', 'sales.post', 'reporting.read'];

/** A fake ApiClient that also serves reports, answering the reporting spec's examples. */
export function reportsClient() {
  const base = fakeClient();
  const reports = {
    listReports: vi.fn<ReportsClient['listReports']>(async () => adaptReportCatalog(parseJsonExact(CATALOG_JSON))),
    runReport: vi.fn<ReportsClient['runReport']>(async (code) => {
      if (code === 'TB') return adaptReportResult(parseJsonExact(TB_MARCH_JSON));
      if (code === 'IS') return adaptReportResult(parseJsonExact(IS_APRIL_JSON));
      if (code === 'BS') return adaptReportResult(parseJsonExact(BS_APRIL_JSON));
      throw new ReportRequestError(`No report ${code}.`, 404, [{ code: 'report.not-found', message: `There is no report ${code}.`, field: 'code' }]);
    }),
    glDetail: vi.fn<ReportsClient['glDetail']>(async () => adaptGlDetailPage(parseJsonExact(GL_MARCH_APRIL_JSON))),
    agedReport: vi.fn<ReportsClient['agedReport']>(async (kind) => adaptAgedReport(parseJsonExact(kind === 'payables' ? AGED_PAYABLES_JSON : AGED_RECEIVABLES_JSON))),
    explainReportCell: vi.fn<ReportsClient['explainReportCell']>(async () => adaptCellExplanation(parseJsonExact(EXPLAIN_1200_CLOSING_JSON))),
  };
  return Object.assign(base, reports);
}

export type FakeReportsClient = ReturnType<typeof reportsClient>;

export function sessionWith(client: FakeReportsClient, scopes: readonly string[] = READER_SCOPES, company: Company = DEMO): Session {
  return {
    client,
    catalog: realCatalog,
    views: [],
    companies: [company],
    company,
    switchCompany: () => {},
    commandLabel: (name) => commandLabelIn(realCatalog, name, 'en'),
    userScopes: scopes,
    permitted: () => true,
  };
}

export function userWith(scopes: readonly string[]): AuthUser {
  return { id: 'p-2', name: 'Dev Accountant', email: 'accountant@dev', tenant: 'dev', scopes: [...scopes], accessToken: 'dev:accountant@dev' };
}

/** The address the router is at, and a Back button. */
function LocationProbe() {
  const location = useLocation();
  const navigate = useNavigate();
  return (
    <>
      <output data-testid="location">{location.pathname + location.search}</output>
      <button type="button" onClick={() => navigate(-1)}>
        Go back
      </button>
    </>
  );
}

/** Renders the report routes at `entries` (the last is current), in `locale`. */
export function renderReports(entries: string[], locale: Locale = 'en') {
  return renderIn(
    <MemoryRouter initialEntries={entries} initialIndex={entries.length - 1}>
      <Routes>
        <Route path="/" element={<p>Home page</p>} />
        <Route path="/reports" element={<ReportsPage />} />
        <Route path="/reports/run/:code" element={<StatementReportPage />} />
        <Route path="/reports/gl-detail" element={<GlDetailReportPage />} />
        <Route path="/reports/aged/:kind" element={<AgedReportPage />} />
        <Route path="/records/:entity/:id" element={<p>Record page</p>} />
      </Routes>
      <LocationProbe />
    </MemoryRouter>,
    locale,
  );
}

/** The current address (path and query). */
export function currentLocation(): URL {
  const text = document.querySelector('[data-testid="location"]')!.textContent ?? '';
  return new URL(text, 'http://localhost');
}

/** The table row that holds `text` (a row header or a cell). */
export function rowOf(container: HTMLElement, text: string | RegExp): HTMLTableRowElement {
  const matches = [...container.querySelectorAll('tr')].filter((tr) => {
    const header = tr.querySelector('th');
    const label = (header?.textContent ?? '').trim();
    return typeof text === 'string' ? label === text || label.startsWith(`${text} `) || label.startsWith(text) : text.test(label);
  });
  if (matches.length === 0) throw new Error(`No row labelled ${String(text)}.`);
  return matches[0] as HTMLTableRowElement;
}

/** The text of every data cell (`td`) of a row, trimmed. */
export function cellTexts(row: HTMLTableRowElement): string[] {
  return [...row.querySelectorAll('td')].map((td) => (td.textContent ?? '').trim());
}

/** The path and query of a link as an object, for order-independent comparison. */
export function linkTarget(link: HTMLElement): { path: string; query: Record<string, string[]> } {
  const url = new URL(link.getAttribute('href') ?? '', 'http://localhost');
  const query: Record<string, string[]> = {};
  for (const [k, v] of url.searchParams) (query[k] ??= []).push(v);
  return { path: url.pathname, query };
}
