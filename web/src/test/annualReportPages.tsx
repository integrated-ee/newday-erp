import { webcrypto } from 'node:crypto';
import type { ReactElement } from 'react';
import { createMemoryRouter, RouterProvider } from 'react-router';
import { AnnualReportPage } from '../annualReport/pages';
import { parseJsonExact } from '../api/adapt';
import { adaptAnnualReportList, adaptAnnualReportMapping, adaptAnnualReportPreview, type AnnualReportsClient } from '../api/annualReports';
import type { DownloadClient } from '../api/downloads';
import { adaptCellExplanation, type ReportsClient } from '../api/reports';
import type { Locale } from '../contracts/types';
import { commandLabelIn } from '../i18n/serverText';
import type { Session } from '../shell/session';
import { arFile, arGivens, arListJson, arMappingJson, arPreviewJson, arRun, type ArWorld } from './annualReportFixtures';
import { fakeClient, result } from './fixtures';
import { renderIn } from './render';
import { toWire, wireDecimal } from './reportFixtures';
import { DEMO, realCatalog } from './vatReturnPages';

/*
 * Shared setup of the annual report page tests (docs/specs/annual-report.md section 7, #89). Each test file mocks
 * `../shell/session` and `../auth/AuthProvider` with the holders it keeps (vi.mock is per file).
 */

// Browsers have both; jsdom may lack them. The page hashes the bytes it downloaded.
if (!globalThis.crypto.subtle) Object.defineProperty(globalThis.crypto, 'subtle', { value: webcrypto.subtle, configurable: true });

function fileBlob(content: string, type: string): Blob {
  const blob = new Blob([content], { type });
  if (typeof blob.arrayBuffer !== 'function') Object.defineProperty(blob, 'arrayBuffer', { value: async () => new TextEncoder().encode(content).buffer });
  return blob;
}

/** The required statement in the *Record the filing?* dialog, and the warning when this page did not download the file. */
export const UPLOADED = "I uploaded this file to the registry's portal";
export const NOT_DOWNLOADED = 'You have not downloaded this file here. Check that the file you uploaded has the same hash.';

/** The person who maps, enters comparatives and files. */
export const FILER_SCOPES = ['reporting.read', 'reporting.admin', 'annual-report.file'];

/** The net of an explain query's accounts, so a dialog's figures are the figures of what was asked. */
function explanationJson(world: ArWorld, query: Parameters<ReportsClient['explainReportCell']>[0]): string {
  const opening = query.from === null;
  const accounts = world.accounts.filter((a) => query.accounts.includes(a.no) && !opening && a.net !== 0);
  const sign = query.flipSign ? -1 : 1;
  const amount = (cents: number) => wireDecimal(`${cents < 0 ? '-' : ''}${(Math.abs(cents) / 100).toFixed(2)}`);
  return toWire({
    query,
    amount: amount(accounts.reduce((sum, a) => sum + sign * a.net, 0)),
    accounts: accounts.map((a) => ({ account: a.no, name: a.name, amount: amount(sign * a.net) })),
    lines: accounts.map((a, i) => ({ sequence: i + 1, index: 0, postingDate: '2026-03-10', documentNo: `DOC-${a.no}`, description: `DOC-${a.no}`, account: a.no, amount: amount(sign * a.net), party: null })),
    truncated: false,
  });
}

/** A fake client over a world: reads answer it, a simulate answers what the command would do, an execute does it. */
export function annualReportClient(world: ArWorld = arGivens(), moreDefinitions: Parameters<typeof arListJson>[1] = []) {
  const base = fakeClient();
  const run = (name: string, payload: Record<string, unknown>, commit: boolean) => {
    const outcome = arRun(world, name, payload);
    if (!outcome) throw new Error(`The page ran an unexpected command ${name}.`);
    if (outcome.errors.length > 0) return result({ status: 'refused', errors: outcome.errors.map((e) => ({ ...e, suggestion: null })) });
    if (commit) outcome.apply();
    return result({ status: commit ? 'committed' : 'simulated', events: outcome.events });
  };
  base.simulate.mockImplementation(async (name, payload) => run(name, payload as Record<string, unknown>, false));
  base.execute.mockImplementation(async (name, payload) => run(name, payload as Record<string, unknown>, true));
  const reads = {
    listAnnualReports: vi.fn<AnnualReportsClient['listAnnualReports']>(async () => adaptAnnualReportList(parseJsonExact(arListJson(world, moreDefinitions)))),
    getAnnualReport: vi.fn<AnnualReportsClient['getAnnualReport']>(async (_definition, _start, on) => adaptAnnualReportPreview(parseJsonExact(arPreviewJson(world, on)))),
    getAnnualReportMapping: vi.fn<AnnualReportsClient['getAnnualReportMapping']>(async () => adaptAnnualReportMapping(parseJsonExact(arMappingJson(world)))),
    explainReportCell: vi.fn<ReportsClient['explainReportCell']>(async (query) => adaptCellExplanation(parseJsonExact(explanationJson(world, query)))),
    download: vi.fn<DownloadClient['download']>(async () => {
      const file = arFile(world);
      if (!file) throw new Error('400: the report has errors.');
      return { blob: fileBlob(file.content, file.mediaType), fileName: file.fileName };
    }),
  };
  return Object.assign(base, reads);
}

export type FakeAnnualReportClient = ReturnType<typeof annualReportClient>;

export function sessionWith(client: FakeAnnualReportClient, scopes: readonly string[] = FILER_SCOPES, notPermitted: readonly string[] = []): Session {
  return {
    client,
    catalog: realCatalog,
    views: [],
    companies: [DEMO],
    company: DEMO,
    switchCompany: () => {},
    commandLabel: (name) => commandLabelIn(realCatalog, name, 'en'),
    userScopes: scopes,
    permitted: (name) => !notPermitted.includes(name),
  };
}

/** The page in a data router, as in the app: its leave guard needs one (#988). Another page is before it in the history. */
export function renderAnnualReport(locale: Locale = 'en', around: (ui: ReactElement) => ReactElement = (ui) => ui) {
  const router = createMemoryRouter(
    [
      { path: '/annual-report', element: <AnnualReportPage /> },
      { path: '/commands/:name', element: <p>Command page</p> },
      { path: '/records/:entity/:id', element: <p>Record page</p> },
      { path: '/elsewhere', element: <p>Elsewhere page</p> },
    ],
    { initialEntries: ['/elsewhere', '/annual-report'], initialIndex: 1 },
  );
  return { router, ...renderIn(around(<RouterProvider router={router} />), locale) };
}
