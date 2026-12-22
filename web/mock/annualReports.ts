// The annual report routes and commands of the mock (spec docs/specs/annual-report.md section 7, #89): the generic report
// T-AR over a small world of accounts, so `npm run dev:mock` and the e2e run can map an account, enter comparatives,
// download the file and record its filing. Not the annual report logic: the real figures come from the C# module.

import {
  AR_DEFINITION,
  AR_END,
  AR_ON,
  AR_START,
  arFile,
  arLatePosting,
  arListJson,
  arMappingJson,
  arPreviewJson,
  arRun,
  arUnmapped,
  type ArOutcome,
  type ArWorld,
} from '../src/test/annualReportFixtures.ts';
import type { MockResponse } from './handlers.ts';

const ok = (json: string): MockResponse => ({ status: 200, body: JSON.parse(json) as unknown });

const refused = (status: number, errors: unknown[]): MockResponse => ({ status, body: { errors } });

export class AnnualReportMock {
  /** AR30's books: account 1700 Equipment has 100.00 and feeds no line. */
  private world: ArWorld = arUnmapped();

  reset(): void {
    this.world = arUnmapped();
  }

  /** A posting dated 31 Dec after the report was filed (AR72); the e2e run asks for it at POST /__annual-report/late-posting. */
  latePosting(): void {
    arLatePosting(this.world);
  }

  /** GET /annual-reports, /annual-reports/{definition}/{start}, its /file and /annual-reports/{definition}/mapping. */
  response(path: string, params: URLSearchParams): MockResponse {
    if (path === '/annual-reports') return ok(arListJson(this.world));
    const [, , definition = '', part = '', file] = path.split('/').map(decodeURIComponent);
    if (definition !== AR_DEFINITION) {
      return refused(404, [{ code: 'annual-report.definition-unknown', message: 'No such annual report.', field: 'definition', rule: 'definition-offered', args: { definition } }]);
    }
    if (part === 'mapping') return ok(arMappingJson(this.world));
    if (part !== AR_START) {
      return refused(404, [{ code: 'annual-report.fiscal-year-not-found', message: 'No such fiscal year.', field: 'fiscalYearStart', rule: 'fiscal-year-exists', args: { start: part } }]);
    }
    const preview = arPreviewJson(this.world, params.get('on') ?? AR_ON);
    if (file === undefined) return ok(preview);
    const content = arFile(this.world);
    if (!content) return refused(400, (JSON.parse(preview) as { errors: unknown[] }).errors);
    return {
      status: 200,
      body: null,
      text: content.content,
      headers: { 'Content-Type': content.mediaType, 'Content-Disposition': `attachment; filename="${content.fileName}"`, 'X-Content-Type-Options': 'nosniff' },
    };
  }

  /** The values of the record `annual-report-year` (AR71): the filings with their files as filed; null before the first one. */
  yearRecord(id: string): Record<string, unknown> | null {
    if (id !== `${AR_DEFINITION}:${AR_START}` || this.world.filings.length === 0) return null;
    return {
      id,
      definition: AR_DEFINITION,
      start: AR_START,
      end: AR_END,
      filings: this.world.filings.map(({ filingNo, on, ...file }) => ({ filingNo, on, version: '2020-01-01', file })),
    };
  }

  /** The three commands; null for any other. */
  run(name: string, payload: Record<string, unknown>): ArOutcome | null {
    return arRun(this.world, name, payload);
  }
}
