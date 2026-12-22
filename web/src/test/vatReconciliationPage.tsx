import { MemoryRouter, Route, Routes, useLocation, useNavigate } from 'react-router';
import { parseJsonExact } from '../api/adapt';
import type { Locale, TypedError } from '../contracts/types';
import { ServerTextContext } from '../i18n/serverText';
import { ReportRequestError } from '../api/reports';
import { adaptVatReconciliation, type VatReconciliationClient, type VatReconciliationReport } from '../api/vatReconciliation';
import { adaptTaxPeriodDetail, adaptTaxPeriodList, type VatReturnsClient } from '../api/vatReturns';
import { VatReconciliationReportPage } from '../reports/pages';
import { realCatalog, reportsClient } from './reportPages';
import { renderIn } from './render';
import { KMD_NOV_DEC_JSON } from './vatReconciliationFixtures';
import { KMD_NOV_OPEN_JSON, PERIODS_JSON } from './vatReturnFixtures';

/*
 * Shared setup of the VAT reconciliation page's tests (docs/specs/standard-reports.md section 5, increment G, #95). Each
 * test file mocks `../shell/session` and `../auth/AuthProvider` with its own holders (vi.mock is per file).
 */

export const PATH = '/reports/vat-reconciliation';

/** SR71's address. */
export const KMD_URL = `${PATH}?returnCode=KMD&from=2026-11-01&to=2026-12-31`;

export const reconciliation = (json: string): VatReconciliationReport => adaptVatReconciliation(parseJsonExact(json));

/** A fake client that serves the reports, the VAT periods (KMD first, then VD) and `json` as the reconciliation. */
export function reconciliationClient(json: string = KMD_NOV_DEC_JSON) {
  return Object.assign(reportsClient(), {
    listTaxPeriods: vi.fn<VatReturnsClient['listTaxPeriods']>(async () => adaptTaxPeriodList(parseJsonExact(PERIODS_JSON))),
    getTaxPeriod: vi.fn<VatReturnsClient['getTaxPeriod']>(async () => adaptTaxPeriodDetail(parseJsonExact(KMD_NOV_OPEN_JSON))),
    vatReconciliation: vi.fn<VatReconciliationClient['vatReconciliation']>(async () => reconciliation(json)),
  });
}

export type FakeReconciliationClient = ReturnType<typeof reconciliationClient>;

/** A refusal with one error, as the server answers it. */
export const refusal = (status: number, error: Partial<TypedError> & { code: string }, retryAfterSeconds?: number) =>
  new ReportRequestError(`refused (${status})`, status, [{ message: `${error.code} (server text)`, ...error } as TypedError], retryAfterSeconds);

/** The contract's text of a code. */
export function serverText(code: string, locale: Locale, part: 'message' | 'nextStep' = 'message'): string {
  const text = realCatalog.messages?.errors[code]?.[part]?.[locale];
  if (!text) throw new Error(`No ${part} of ${code} in ${locale}.`);
  return text;
}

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

/** Renders the page at the last of `entries`. */
export function renderReconciliation(entries: string[] = [KMD_URL], locale: Locale = 'en') {
  return renderIn(
    // The app frame provides the contract's texts around every page.
    <ServerTextContext.Provider value={realCatalog.messages ?? null}>
      <MemoryRouter initialEntries={entries} initialIndex={entries.length - 1}>
        <Routes>
          <Route path="/" element={<p>Home page</p>} />
          <Route path="/reports" element={<p>Report list</p>} />
          <Route path={PATH} element={<VatReconciliationReportPage />} />
          <Route path="*" element={<p>Another page</p>} />
        </Routes>
        <LocationProbe />
      </MemoryRouter>
    </ServerTextContext.Provider>,
    locale,
  );
}

/** The text of a cell: runs of ASCII whitespace as one space; the no-break space of Estonian amounts is kept. */
const cellText = (cell: Element) => (cell.textContent ?? '').replace(/[ \t\n\r]+/g, ' ').replace(/^ | $/g, '');

/** Every row of a table as the texts of all its cells, the header row first. */
export function tableTexts(table: HTMLElement): string[][] {
  return [...table.querySelectorAll('tr')].map((tr) => [...tr.querySelectorAll('th, td')].map(cellText));
}

/** The one row whose cells include every one of `texts` (a string: the whole cell). */
export function rowWith(table: HTMLElement, ...texts: (string | RegExp)[]): HTMLTableRowElement {
  const rows = [...table.querySelectorAll('tr')].filter((tr) => {
    const cells = [...tr.querySelectorAll('th, td')].map(cellText);
    return texts.every((text) => cells.some((cell) => (typeof text === 'string' ? cell === text : text.test(cell))));
  });
  if (rows.length !== 1) throw new Error(`${rows.length} rows with ${texts.map(String).join(', ')}.`);
  return rows[0]!;
}

/** How often `text` stands in what the page shows. */
export const occurrences = (text: string) => (document.body.textContent ?? '').split(text).length - 1;
