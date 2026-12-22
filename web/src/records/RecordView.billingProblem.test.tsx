import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen, waitFor } from '@testing-library/react';
import { adaptCatalog, adaptRecord, parseJsonExact } from '../api/adapt';
import type { Locale, RecordMeta } from '../contracts/types';
import { formatDate } from '../format/date';
import { ServerTextContext } from '../i18n/serverText';
import { fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { RecordView } from './RecordView';

// #748, spec docs/specs/slice-4/contracts.md C54 and C68 (the record parts, "delivered later" by #748): the contract
// record's `billingProblem` (ContractView.BillingProblem: the refused period, the first and latest billing date and the
// errors as code, field, rule, args and suggested command) is shown with each error's catalogue text and next step,
// filled from its args, in the screen's language and date format. Today the metadata types the field as `text` and the
// record shows nothing.
//
// The record comes through the real adapter in the form the server sends ContractView (Args is
// IReadOnlyDictionary<string, string>, so a JSON object), with the real contracts/ui-metadata.json and its catalogue.

const COMPANY = '0d000000-0000-4000-8000-0000000000c1';
const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));
const records = catalog.records ?? [];

function contractMeta(): RecordMeta {
  const m = records.find((r) => r.entity === 'contract');
  if (!m) throw new Error('the real metadata has no record contract');
  return m;
}

/** C54: CT-5 in USD, refused on 1 Nov because no USD rate was valid on 1 Nov. */
const noRate = {
  periodStart: '2026-11-01',
  periodEnd: '2026-11-30',
  firstBillingDate: '2026-11-01',
  latestBillingDate: '2026-11-01',
  errors: [{ code: 'currency.no-rate', field: 'currency', rule: 'rate-valid-on-date', args: { currency: 'USD', date: '2026-11-01' }, suggestedCommand: 'currency.set-exchange-rate' }],
};

/** C68 (as C50): CT-8, refused on 1 Nov because the customer is blocked; the error has no args. */
const blocked = {
  periodStart: '2026-11-01',
  periodEnd: '2026-11-30',
  firstBillingDate: '2026-11-01',
  latestBillingDate: '2026-11-01',
  errors: [{ code: 'customer.blocked', field: 'customerId', rule: 'customer-not-blocked', args: null, suggestedCommand: 'customer.update' }],
};

/** GET /records/contract/{code} as the server answers it. No other value holds a November date. */
function contract(code: string, currency: string, billingProblem: unknown) {
  return adaptRecord(
    parseJsonExact(
      JSON.stringify({
        id: code,
        entity: 'contract',
        stream: `contracts.contract/${COMPANY}:${code}`,
        version: 3,
        values: {
          code,
          description: `Hosting ${code}`,
          customer: { id: 'cust-5', label: 'Nordic Design AB' },
          startDate: '2026-01-01',
          endDate: null,
          interval: 'monthly',
          timing: 'in-advance',
          currency,
          reference: null,
          lines: [],
          indexations: [],
          periods: [],
          billingProblem,
        },
      }),
    ),
  );
}

async function show(code: string, data: ReturnType<typeof contract>, locale: Locale = 'en') {
  const client = fakeClient();
  client.getRecord.mockImplementation(async () => data);
  renderIn(
    <ServerTextContext.Provider value={catalog.messages ?? null}>
      <RecordView
        meta={contractMeta()}
        id={code}
        client={client}
        companyId={COMPANY}
        records={records}
        queries={catalog.queries}
        commands={catalog.commands}
        currency="EUR"
        commandLabel={(c) => c}
        onAction={vi.fn()}
        onOpenRecord={vi.fn()}
        today="2026-11-10"
      />
    </ServerTextContext.Provider>,
    locale,
  );
  await screen.findByRole('heading', { level: 1, name: `Hosting ${code}` });
}

/** The page's text with whitespace collapsed (the sentence may sit in one element or be followed by others). */
const pageText = () => (document.body.textContent ?? '').replace(/\s+/g, ' ');

async function expectShown(...texts: string[]) {
  await waitFor(() => {
    for (const text of texts) expect(pageText(), `the record must show "${text}"`).toContain(text);
  });
}

describe('#748 C54: a contract refused for a missing exchange rate', () => {
  it('in English: the catalogue text and next step, filled with USD and 1 Nov in the screen format, and the period', async () => {
    await show('CT-5', contract('CT-5', 'USD', noRate));

    const nov1 = formatDate('2026-11-01', 'en');
    await expectShown(`Currency USD has no exchange rate valid on ${nov1}.`, `Set an exchange rate of USD valid from ${nov1} or earlier.`, formatDate('2026-11-30', 'en'));
    expect(pageText(), 'the args are filled in, not shown as placeholders').not.toMatch(/\{currency\}|\{date(:date)?\}/);
  });

  it('in Estonian exactly: "Valuutal USD pole kuupäeval 01.11.2026 kehtivat vahetuskurssi." and its next step', async () => {
    await show('CT-5', contract('CT-5', 'USD', noRate), 'et');

    await expectShown('Valuutal USD pole kuupäeval 01.11.2026 kehtivat vahetuskurssi.', 'Määra valuutale USD vahetuskurss, mis kehtib kuupäevast 01.11.2026 või varem.', '30.11.2026');
    expect(pageText(), 'no English text on the Estonian screen').not.toContain('has no exchange rate');
  });
});

describe('#748 C68: a contract refused because the customer is blocked (no args)', () => {
  it('in English: the catalogue text and next step; the period 1-30 Nov and the billing date 1 Nov', async () => {
    await show('CT-8', contract('CT-8', 'EUR', blocked));

    // The text has no date, so 1 Nov can only come from the period start and the billing dates.
    await expectShown('The customer is blocked.', 'Unblock the customer if new invoices are allowed again.', formatDate('2026-11-01', 'en'), formatDate('2026-11-30', 'en'));
  });

  it('in Estonian: the catalogue text and next step, the dates as 01.11.2026 and 30.11.2026', async () => {
    await show('CT-8', contract('CT-8', 'EUR', blocked), 'et');

    await expectShown('Klient on blokeeritud.', 'Eemalda kliendilt blokeering, kui uued arved on jälle lubatud.', '01.11.2026', '30.11.2026');
  });
});

describe('#748 a contract without a billing problem', () => {
  it('control: shows no refusal text and no refused period', async () => {
    await show('CT-1', contract('CT-1', 'EUR', null));

    const text = pageText();
    expect(text).not.toContain('has no exchange rate');
    expect(text).not.toContain('The customer is blocked.');
    expect(text).not.toContain(formatDate('2026-11-30', 'en'));
  });
});
