// The key figures route of the mock (spec docs/specs/home-key-figures.md §8, #403): the spec's example answers, so
// `npm run dev:mock`, the e2e and the screenshot run show the home page's panel. Not the figures' logic: the real
// figures come from the C# KeyFiguresService.

import { KEY_FIGURES_EMPTY_JSON, KEY_FIGURES_FULL_JSON, KEY_FIGURES_NARROW_JSON } from '../src/test/keyFiguresFixtures.ts';
import type { MockResponse } from './handlers.ts';

/** The work item of the country pack updates (spec auto-pack-updates §7), after the other items. */
const PACK_UPDATES = { code: 'pack-updates', labels: { en: 'Country pack updates', et: 'Riigipaketi uuendused' }, more: false, link: { kind: 'page', target: 'system-modules', parameters: [] } };

/**
 * Answers GET /home/key-figures: HK10's answer for Demo (HK40's, work only, without reporting.read), HK21's for Näidis.
 * A caller who may apply country packs (setup.admin) also gets the item `pack-updates` (#505), counting 1 while the
 * company's EE pack needs attention.
 */
export function keyFiguresResponse(method: string, companyId: string, scopes: readonly string[], asOf: string | null, packNeedsAttention = false): MockResponse {
  if (method !== 'GET') return { status: 404, body: { errors: [{ code: 'mock.not-found', message: `No mock route ${method} /home/key-figures.`, field: null, rule: null }] } };
  if (!companyId) return { status: 400, body: { errors: [{ code: 'auth.company-required', message: 'Name the company in the X-Company-Id header.', field: 'companyId', rule: null }] } };
  const json = companyId === 'demo' ? (scopes.includes('reporting.read') ? KEY_FIGURES_FULL_JSON : KEY_FIGURES_NARROW_JSON) : KEY_FIGURES_EMPTY_JSON;
  const body = JSON.parse(json) as Record<string, unknown> & { work: unknown[] };
  if (scopes.includes('setup.admin')) body.work = [...body.work, { ...PACK_UPDATES, count: packNeedsAttention ? 1 : 0 }];
  return { status: 200, body: asOf ? { ...body, asOf } : body };
}
