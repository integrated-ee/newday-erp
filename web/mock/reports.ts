// The report routes of the mock (spec docs/specs/reports-and-navigation-ui.md, Mock server): the reporting spec's
// example data, so `npm run dev:mock` and the screenshot run show the report pages. Not the reporting logic: every
// period answers the same example (the real numbers come from the C# reporting module).

import {
  AGED_PAYABLES_JSON,
  AGED_RECEIVABLES_JSON,
  BS_APRIL_JSON,
  CATALOG_JSON,
  EXPLAIN_1200_CLOSING_JSON,
  GL_MARCH_APRIL_JSON,
  IS_APRIL_JSON,
  TB_MARCH_JSON,
} from '../src/test/reportFixtures.ts';
import type { MockResponse } from './handlers.ts';

const STATEMENTS: Record<string, string> = { TB: TB_MARCH_JSON, BS: BS_APRIL_JSON, IS: IS_APRIL_JSON };

const ok = (json: string): MockResponse => ({ status: 200, body: JSON.parse(json) as unknown });

const refused = (status: number, code: string, message: string, field: string | null): MockResponse => ({
  status,
  body: { errors: [{ code, message, field, rule: null }] },
});

/** Answers GET /reports, /reports/run/{code}, /reports/gl-detail, /reports/aged/{kind} and POST /reports/explain. */
export function reportResponse(method: string, path: string): MockResponse {
  if (method === 'POST') {
    return path === '/reports/explain' ? ok(EXPLAIN_1200_CLOSING_JSON) : refused(404, 'mock.not-found', `No mock route POST ${path}.`, null);
  }
  if (path === '/reports') return ok(CATALOG_JSON);
  if (path === '/reports/gl-detail') return ok(GL_MARCH_APRIL_JSON);
  const run = /^\/reports\/run\/([^/]+)$/.exec(path);
  if (run) {
    const code = decodeURIComponent(run[1] ?? '');
    const json = STATEMENTS[code];
    return json ? ok(json) : refused(404, 'report.not-found', `There is no report with the code ${code}.`, 'code');
  }
  const aged = /^\/reports\/aged\/([^/]+)$/.exec(path);
  if (aged) {
    if (aged[1] === 'receivables') return ok(AGED_RECEIVABLES_JSON);
    if (aged[1] === 'payables') return ok(AGED_PAYABLES_JSON);
    return refused(400, 'contract.invalid-payload', "The aged report is 'receivables' or 'payables'.", 'kind');
  }
  return refused(404, 'mock.not-found', `No mock route GET ${path}.`, null);
}
