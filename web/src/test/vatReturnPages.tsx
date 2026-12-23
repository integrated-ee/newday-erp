import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { MemoryRouter, Route, Routes, useLocation } from 'react-router';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { Company } from '../api/client';
import { adaptTaxPeriodDetail, adaptTaxPeriodList, type VatReturnsClient } from '../api/vatReturns';
import type { AuthUser } from '../auth/auth';
import type { Locale } from '../contracts/types';
import { commandLabelIn } from '../i18n/serverText';
import type { Session } from '../shell/session';
import { VatPeriodPage, VatReturnsPage } from '../vatReturns/pages';
import { fakeClient } from './fixtures';
import { renderIn } from './render';
import { KMD_NOV_OPEN_JSON, PERIODS_JSON } from './vatReturnFixtures';

/*
 * Shared setup of the VAT returns page tests (docs/specs/vat-returns-web.md §6, #373). Each test file mocks
 * `../shell/session` and `../auth/AuthProvider` with the holders it keeps (vi.mock is per file).
 */

/** The generated UI metadata: record types (document links) and the localized error messages. */
export const realCatalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));

export const DEMO: Company = { id: 'demo', name: 'Demo OÜ', registrationNumber: '12345678', baseCurrency: 'EUR', timeZone: 'Europe/Tallinn' };

/** The bookkeeper who reads and files VAT returns. */
export const FILER_SCOPES = ['reporting.read', 'vat.file'];

/** A fake ApiClient that also serves VAT returns: the list of VR1 and, unless told otherwise, the detail of VR10. */
export function vatClient(detailJson: string | string[] = KMD_NOV_OPEN_JSON) {
  const details = Array.isArray(detailJson) ? [...detailJson] : [detailJson];
  const base = fakeClient();
  const vat = {
    listTaxPeriods: vi.fn<VatReturnsClient['listTaxPeriods']>(async () => adaptTaxPeriodList(parseJsonExact(PERIODS_JSON))),
    // Each call answers the next detail; the last one repeats (a re-read after filing can show the new state).
    getTaxPeriod: vi.fn<VatReturnsClient['getTaxPeriod']>(async () => adaptTaxPeriodDetail(parseJsonExact(details.length > 1 ? details.shift()! : details[0]!))),
  };
  return Object.assign(base, vat);
}

export type FakeVatClient = ReturnType<typeof vatClient>;

/** A session whose person has `scopes` and may run every command but `notPermitted`. */
export function sessionWith(client: FakeVatClient, scopes: readonly string[] = FILER_SCOPES, notPermitted: readonly string[] = []): Session {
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

export function userWith(scopes: readonly string[]): AuthUser {
  return { id: 'p-2', name: 'Dev Accountant', email: 'accountant@dev', tenant: 'dev', scopes: [...scopes], accessToken: 'dev:accountant@dev' };
}

function LocationProbe() {
  const location = useLocation();
  return <output data-testid="location">{location.pathname + location.search}</output>;
}

/** Renders the VAT returns routes at `entries` (the last is current), in `locale`. */
export function renderVat(entries: string[], locale: Locale = 'en') {
  return renderIn(
    <MemoryRouter initialEntries={entries} initialIndex={entries.length - 1}>
      <Routes>
        <Route path="/vat-returns" element={<VatReturnsPage />} />
        <Route path="/vat-returns/:returnCode/:periodStart" element={<VatPeriodPage />} />
        <Route path="/records/:entity/:id" element={<p>Record page</p>} />
      </Routes>
      <LocationProbe />
    </MemoryRouter>,
    locale,
  );
}

/** The table row that holds a row header or cell starting with `text`. */
export function rowOf(container: HTMLElement, text: string): HTMLTableRowElement {
  const rows = [...container.querySelectorAll('tr')].filter((tr) => {
    const header = tr.querySelector('th');
    const label = (header?.textContent ?? '').trim();
    return label === text || label.startsWith(`${text} `);
  });
  if (rows.length === 0) throw new Error(`No row labelled ${text}.`);
  return rows[0] as HTMLTableRowElement;
}

/**
 * The text of every cell of a row (headers and data): runs of ASCII whitespace collapsed to one space, trimmed. The
 * no-break space (U+00A0) of Estonian amounts is kept (`3\u00a0700,00`), as the spec requires it; `\s` would match it.
 */
export function rowTexts(row: HTMLTableRowElement): string[] {
  return [...row.querySelectorAll('th, td')].map((cell) => (cell.textContent ?? '').replace(/[ \t\n\r]+/g, ' ').replace(/^ | $/g, ''));
}

/** Captures what the page saves: the file name and the blob of each download. */
export function captureDownloads() {
  const saved: { name: string; blob: Blob }[] = [];
  const urlApi = URL as unknown as { createObjectURL?: (b: Blob) => string; revokeObjectURL?: (u: string) => void };
  const originalCreate = urlApi.createObjectURL;
  const originalRevoke = urlApi.revokeObjectURL;
  let last: Blob | null = null;
  urlApi.createObjectURL = (blob: Blob) => {
    last = blob;
    return 'blob:vat';
  };
  urlApi.revokeObjectURL = () => {};
  const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) {
    if (last) saved.push({ name: this.download, blob: last });
  });
  return {
    saved,
    restore: () => {
      click.mockRestore();
      urlApi.createObjectURL = originalCreate;
      urlApi.revokeObjectURL = originalRevoke;
    },
  };
}

/** The text of a blob (jsdom's Blob may lack `text()`). */
export function blobText(blob: Blob): Promise<string> {
  if (typeof blob.text === 'function') return blob.text();
  return new Promise((resolveText, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolveText(String(reader.result));
    reader.onerror = () => reject(reader.error);
    reader.readAsText(blob);
  });
}
