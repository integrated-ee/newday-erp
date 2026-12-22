// The VAT returns routes of the mock (spec docs/specs/vat-returns-web.md, #373): the spec's example periods, so
// `npm run dev:mock` and the screenshot run show the VAT returns pages. Not the tax returns logic: the real returns
// come from the C# tax returns module.

import {
  KMD_JAN_UNFINISHED_JSON,
  KMD_NOV_FILED_LATE_JSON,
  KMD_NOV_OPEN_JSON,
  PERIODS_JSON,
  VD_DEC_NOT_REQUIRED_JSON,
  VD_NOV_JSON,
} from '../src/test/vatReturnFixtures.ts';
import { KMD_NOV_DEC_JSON, KMD_NO_PERIOD_JSON, VD_NO_CHECKS_JSON } from '../src/test/vatReconciliationFixtures.ts';
import type { MockResponse } from './handlers.ts';

const PERIODS: Record<string, string> = {
  'KMD/2027-01-01': KMD_JAN_UNFINISHED_JSON,
  'KMD/2026-12-01': KMD_NOV_OPEN_JSON,
  'KMD/2026-11-01': KMD_NOV_FILED_LATE_JSON,
  'KMD/2026-10-01': KMD_NOV_OPEN_JSON,
  'VD/2026-11-01': VD_NOV_JSON,
  'VD/2026-12-01': VD_DEC_NOT_REQUIRED_JSON,
};

const ok = (json: string): MockResponse => ({ status: 200, body: JSON.parse(json) as unknown });

const RECONCILIATIONS: Record<string, string> = { KMD: KMD_NOV_DEC_JSON, VD: VD_NO_CHECKS_JSON };

/** GET /vat/reconciliation/{returnCode}: the spec's example, whatever the range; a range before it holds no period. */
function reconciliationResponse(returnCode: string, from: string, to: string): MockResponse {
  const json = RECONCILIATIONS[returnCode];
  if (!json) return { status: 404, body: { errors: [{ code: 'vat.return-unknown', message: 'This tax return is not offered to the company.', field: 'returnCode', rule: 'return-offered' }] } };
  if (from > to) {
    const message = 'The range must not start before 1 January 1900 or end before it starts.';
    return { status: 400, body: { errors: [{ code: 'vat.reconciliation-range-invalid', message, field: 'from', rule: 'reconciliation-range' }] } };
  }
  return ok(to < '2026-11-01' ? KMD_NO_PERIOD_JSON : json);
}

/** Answers GET /vat/periods, GET /vat/periods/{returnCode}/{periodStart} and GET /vat/reconciliation/{returnCode}. */
export function vatReturnsResponse(method: string, path: string, params: URLSearchParams = new URLSearchParams()): MockResponse {
  if (method !== 'GET') return { status: 404, body: { errors: [{ code: 'mock.not-found', message: `No mock route ${method} ${path}.`, field: null, rule: null }] } };
  if (path === '/vat/periods') return ok(PERIODS_JSON);
  const reconciliation = /^\/vat\/reconciliation\/([^/]+)$/.exec(path);
  if (reconciliation) return reconciliationResponse(decodeURIComponent(reconciliation[1] ?? ''), params.get('from') ?? '', params.get('to') ?? '');
  const period = /^\/vat\/periods\/([^/]+)\/([^/]+)$/.exec(path);
  const key = period ? `${decodeURIComponent(period[1] ?? '')}/${decodeURIComponent(period[2] ?? '')}` : '';
  const json = PERIODS[key];
  if (json) return ok(json);
  return { status: 404, body: { errors: [{ code: 'vat.return-unknown', message: 'This tax return is not offered to the company.', field: 'returnCode', rule: 'return-offered' }] } };
}
