// The System and modules route of the mock (spec docs/specs/system-modules.md §5 "Mock", #408; auto-pack-updates AP68,
// #505): the demo company's EE pack was updated automatically from 11 to 17 and two changes wait for confirmation (the
// notice unread), so `npm run dev:mock` and the e2e can show the status, the notice, the update preview and Mark as read.
// `countrypack.apply` (setup.admin) moves EE to 17; `countrypack.acknowledge-update` marks the notice read. Not the
// server's logic: the real answer comes from SystemOverview.

import type { EventSummary } from '../src/contracts/types.ts';
import { EE_AUTO_NEEDS_CONFIRMATION, systemAnswer, type AutoUpdateFixture } from '../src/test/systemFixtures.ts';
import type { MockResponse } from './handlers.ts';

/** The latest EE pack version the mock's localization declares. */
export const MOCK_EE_LATEST = 17;

/** A company's EE pack in the mock: the version applied in full and the notice of its automatic update. */
export type MockEePack = { applied: number; auto: AutoUpdateFixture | null };

/** The EE pack per company after a reset: the demo company was updated automatically and needs confirmation. */
export function seedEePacks(): Map<string, MockEePack> {
  return new Map<string, MockEePack>([
    ['demo', { applied: 11, auto: { ...EE_AUTO_NEEDS_CONFIRMATION } }],
    ['naidis', { applied: MOCK_EE_LATEST, auto: null }],
  ]);
}

/** GET /system/modules for a company of the mock, with its EE pack (EU 1/1). */
export function systemModulesResponse(companyId: string, ee: MockEePack | undefined): MockResponse {
  if (!companyId) return { status: 400, body: { errors: [{ code: 'auth.company-required', message: 'Name the company in the X-Company-Id header.', field: 'companyId', rule: null }] } };
  return { status: 200, body: systemAnswer({ country: 'EE', ee: ee?.applied ?? null, eu: 1, eeLatest: MOCK_EE_LATEST, eeAuto: ee?.auto ?? null }) };
}

/**
 * True when the company's EE pack counts on the home item `pack-updates` (spec auto-pack-updates §7): its automatic
 * update is unread, or changes wait, or it was refused.
 */
export function eePackNeedsAttention(ee: MockEePack | undefined): boolean {
  if (!ee?.auto) return false;
  const behind = ee.applied < MOCK_EE_LATEST && ee.auto.version === MOCK_EE_LATEST;
  return !ee.auto.acknowledged || (behind && (ee.auto.refused.length > 0 || ee.auto.heldCount > 0));
}

/**
 * What applying the EE pack at the latest version does in the mock: after the automatic run only the two held steps are
 * left (the 1500 update and the GOODS inventory setup); without one, a few of the real pack's events.
 */
export function eePackEvents(companyId: string, ee: MockEePack | undefined): EventSummary[] {
  const applied: EventSummary = { type: 'countrypack.applied', data: { packCode: 'EE', version: MOCK_EE_LATEST, country: 'EE' }, stream: `finance.setup-pack/${companyId}:EE` };
  if (ee?.auto) {
    return [
      applied,
      { type: 'account.updated', data: { no: '1500', name: 'Kaubad', category: 'asset', directPosting: false, blocked: false }, stream: `finance.account/${companyId}:1500` },
      { type: 'inventory.posting-setup-set', data: { productGroup: 'GOODS', inventoryAccount: '1500', adjustmentAccount: '4000' }, stream: `inventory.posting-setup/${companyId}:GOODS` },
    ];
  }

  return [
    applied,
    { type: 'account.created', data: { no: '1350', name: 'Maksu- ja Tolliameti ettemaksukonto', category: 'asset', directPosting: true }, stream: `finance.account/${companyId}:1350` },
    { type: 'account.created', data: { no: '3520', name: 'Realiseerimata kursikasum', category: 'income', directPosting: true }, stream: `finance.account/${companyId}:3520` },
    { type: 'tax.category-created', data: { code: 'OUTSIDE-SCOPE', name: 'Väljaspool maksustamisala' }, stream: `finance.tax-category/${companyId}:OUTSIDE-SCOPE` },
  ];
}
