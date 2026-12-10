import { screen, waitFor, within } from '@testing-library/react';
import type { PlanBody, PlanClient, PlanOutcome, PlanStepOutcome } from '../api/plans';
import type { CommandMeta, Locale, RecordAction, RecordActionEach, RecordData, TypedError } from '../contracts/types';
import { ServerTextContext } from '../i18n/serverText';
import { commandIdField, fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { flat, rateText, rateWarning, realMessages } from '../test/warningFixtures';
import { EachAction } from './EachAction';

// docs/specs/command-warnings.md section 9 "Plans (Each)" (#324), CW85–CW91: the one shipped Each action warns about
// nothing, so a test-built action "Record all" runs payment.record-received over three bank entries E-1, E-2, E-3, and
// plan doubles return the real warning payment.bank-rate-deviates (rate 1.25, table rate 1.0832). Each step's warnings
// show on its row (text alone, decision 14), a count above the table, follow-ups' warnings after the table named by the
// command's label, the same after executing and while waiting; a refused plan shows its refusal only.

const each: RecordActionEach = {
  query: 'bank-entry.list',
  filters: { statementId: '$self' },
  rowPrefill: { reference: '$row.entryNo', customerId: '$row.customerId', amount: '$row.amount', currency: '$row.currency', bankAmount: '$row.bankAmount' },
  asked: ['postingDate'],
};

const action: RecordAction & { each: RecordActionEach } = {
  command: 'payment.record-received',
  label: { en: 'Record all', et: 'Registreeri kõik' },
  prefill: { bankAccount: '1020' },
  each,
};

const receive: CommandMeta = {
  name: 'payment.record-received',
  module: 'payments',
  label: { en: 'Record received payment', et: 'Registreeri laekumine' },
  simulate: true,
  fields: [
    commandIdField,
    { name: 'customerId', type: 'text', required: true, label: { en: 'Customer', et: 'Klient' } },
    { name: 'postingDate', type: 'date', required: true, label: { en: 'Posting date', et: 'Kande kuupäev' } },
    { name: 'bankAccount', type: 'text', required: true, label: { en: 'Bank or cash account', et: 'Panga- või kassakonto' } },
    { name: 'amount', type: 'decimal', required: true, label: { en: 'Amount', et: 'Summa' } },
    { name: 'currency', type: 'text', required: false, label: { en: 'Currency', et: 'Valuuta' } },
    { name: 'reference', type: 'text', required: false, label: { en: 'Payment reference', et: 'Viitenumber' } },
    { name: 'bankAmount', type: 'decimal', required: false, label: { en: 'Amount in account currency', et: 'Summa konto valuutas' } },
  ],
};

const record: RecordData = { id: 'ST-1', entity: 'bank-statement', stream: 'banking.statement/ST-1', version: 1, values: { statementId: 'ST-1' } };

const entries = ['E-1', 'E-2', 'E-3'].map((no) => ({ id: no, entryNo: no, customerId: 'cust-1', amount: '100.00', currency: 'USD', bankAmount: no === 'E-2' ? '80.00' : '108.32' }));

const labels: Record<Locale, Record<string, string>> = {
  en: { 'payment.record-received': 'Record received payment' },
  et: { 'payment.record-received': 'Registreeri laekumine' },
};

const journal = [
  { account: '1020', debit: '108.32', credit: '0', currency: 'EUR' },
  { account: '2300', debit: '0', credit: '108.32', currency: 'EUR' },
];

/** One outcome step per plan step; `warned` lists the step indexes that carry the rate warning. */
function steps(plan: PlanBody, warned: number[]): PlanStepOutcome[] {
  return plan.steps.map((s, i) => ({
    command: s.command,
    commandId: String(s.input.commandId),
    succeeded: true,
    journalLines: journal,
    errors: [],
    warnings: warned.includes(i) ? [rateWarning] : [],
  }));
}

function outcome(stepList: PlanStepOutcome[], committed: boolean): PlanOutcome {
  return { succeeded: true, committed, steps: stepList, errors: [], warnings: stepList.flatMap((s) => s.warnings) };
}

type Plans = PlanClient & { simulatePlan: ReturnType<typeof vi.fn>; executePlan: ReturnType<typeof vi.fn> };

function plans(simulate: (plan: PlanBody) => PlanOutcome, execute?: (plan: PlanBody) => PlanOutcome): Plans {
  return {
    simulatePlan: vi.fn(async (plan: PlanBody) => simulate(plan)),
    executePlan: vi.fn(async (plan: PlanBody) => (execute ?? simulate)(plan)),
  };
}

function render(planClient: PlanClient, locale: Locale = 'en') {
  const client = fakeClient();
  client.queryPage.mockResolvedValue({ rows: entries, nextAfter: null });
  const utils = renderIn(
    <ServerTextContext.Provider value={realMessages}>
      <EachAction
        action={action}
        command={receive}
        label={action.label![locale]}
        record={record}
        client={client}
        plans={planClient}
        companyId="c1"
        planMaxSteps={250}
        today="2026-11-20"
        commandLabel={(name) => labels[locale][name] ?? name}
        onCommitted={vi.fn()}
      />
    </ServerTextContext.Provider>,
    locale,
  );
  return { client, ...utils };
}

async function simulate(user: ReturnType<typeof renderIn>['user'], locale: Locale = 'en') {
  await user.click(screen.getByRole('button', { name: action.label![locale] }));
  const dialog = await screen.findByRole('dialog');
  await user.click(within(dialog).getByRole('button', { name: locale === 'en' ? 'Simulate' : 'Simuleeri' }));
  return dialog;
}

/** The table row of entry <no>. */
function rowOf(dialog: HTMLElement, no: string): HTMLElement {
  const row = within(dialog)
    .getAllByRole('row')
    .find((r) => within(r).queryAllByRole('cell').length > 0 && flat(r).includes(no));
  if (!row) throw new Error(`no row for ${no}`);
  return row;
}

describe('CW85–CW87 a simulated plan shows its warnings', () => {
  it('CW85 English: the count above the table, the warning on row E-2 without a field label, Execute enabled', async () => {
    // [SCENARIO] CW85
    const planClient = plans((plan) => outcome(steps(plan, [1]), false));
    const { user } = render(planClient);

    const dialog = await simulate(user);

    expect(await within(dialog).findByText('1 warning — check it before you execute.')).toBeInTheDocument();
    const table = within(dialog).getByRole('table');
    expect(within(dialog).getByText('1 warning — check it before you execute.').compareDocumentPosition(table) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    const e2 = flat(rowOf(dialog, 'E-2'));
    expect(e2).toContain('Warning');
    expect(e2).toContain(rateText.en);
    expect(e2, 'Each rows show the text alone (decision 14)').not.toContain('Amount in account currency:');
    for (const other of ['E-1', 'E-3']) {
      expect(flat(rowOf(dialog, other))).not.toContain(rateText.en);
    }
    expect(within(dialog).getByRole('button', { name: 'Execute' })).toBeEnabled();
  });

  it('CW86 Estonian: the count and the Estonian text', async () => {
    // [SCENARIO] CW86
    const planClient = plans((plan) => outcome(steps(plan, [1]), false));
    const { user } = render(planClient, 'et');

    const dialog = await simulate(user, 'et');

    expect(await within(dialog).findByText('1 hoiatus — vaata see enne käivitamist üle.')).toBeInTheDocument();
    const e2 = flat(rowOf(dialog, 'E-2'));
    expect(e2).toContain('Hoiatus');
    expect(e2).toContain(rateText.et);
  });

  it.each([
    ['en', '3 warnings — check them before you execute.'],
    ['et', '3 hoiatust — vaata need enne käivitamist üle.'],
  ] as const)('CW87 three warned steps: the many form (%s)', async (locale, text) => {
    // [SCENARIO] CW87
    const planClient = plans((plan) => outcome(steps(plan, [0, 1, 2]), false));
    const { user } = render(planClient, locale);

    const dialog = await simulate(user, locale);

    expect(await within(dialog).findByText(text)).toBeInTheDocument();
  });
});

describe('CW88, CW90 executing keeps the warnings', () => {
  it.each([
    ['en', 'Done: 3 committed.', 'With warnings:', `E-2: ${rateText.en}`],
    ['et', 'Valmis: 3 kinnitatud.', 'Hoiatustega:', `E-2: ${rateText.et}`],
  ] as const)('CW88 Done, then With warnings and the E-2 line (%s)', async (locale, done, heading, line) => {
    // [SCENARIO] CW88
    const planClient = plans((plan) => outcome(steps(plan, [1]), false), (plan) => outcome(steps(plan, [1]), true));
    const { user } = render(planClient, locale);
    const dialog = await simulate(user, locale);

    await user.click(await within(dialog).findByRole('button', { name: locale === 'en' ? 'Execute' : 'Käivita' }));

    await waitFor(() => expect(planClient.executePlan).toHaveBeenCalledTimes(1));
    expect(await within(dialog).findByText(done)).toBeInTheDocument();
    const text = flat(dialog);
    expect(text).toContain(heading);
    expect(text).toContain(line);
    expect(text.indexOf(done)).toBeLessThan(text.indexOf(heading));
  });

  it('CW90 waiting for approval: the waiting text, then With warnings and the E-2 line', async () => {
    // [SCENARIO] CW90 (decision 11)
    const planClient = plans((plan) => outcome(steps(plan, [1]), false));
    const { user } = render(planClient);
    const dialog = await simulate(user);

    await user.click(await within(dialog).findByRole('button', { name: 'Execute' }));

    const waiting = 'Waiting for approval: the plan of 3 steps runs once a person approves it.';
    expect(await within(dialog).findByText(waiting)).toBeInTheDocument();
    const text = flat(dialog);
    expect(text).toContain('With warnings:');
    expect(text).toContain(`E-2: ${rateText.en}`);
    expect(text.indexOf(waiting)).toBeLessThan(text.indexOf('With warnings:'));
    expect(text).not.toContain('Done');
  });
});

describe('CW89 a follow-up step’s warning shows after the table, named by its command', () => {
  it.each([
    ['en', `Record received payment: ${rateText.en}`],
    ['et', `Registreeri laekumine: ${rateText.et}`],
  ] as const)('%s', async (locale, line) => {
    // [SCENARIO] CW89: the follow-up's command id is not in the plan.
    const planClient = plans((plan) => {
      const followUp: PlanStepOutcome = {
        command: 'payment.record-received',
        commandId: '99999999-9999-4999-8999-999999999999',
        succeeded: true,
        journalLines: [],
        errors: [],
        warnings: [rateWarning],
      };
      return outcome([...steps(plan, []), followUp], false);
    });
    const { user } = render(planClient, locale);

    const dialog = await simulate(user, locale);

    await waitFor(() => expect(flat(dialog)).toContain(line));
    const table = within(dialog).getByRole('table');
    expect(flat(table), 'the follow-up is not a row of the table').not.toContain(locale === 'en' ? rateText.en : rateText.et);
    for (const no of ['E-1', 'E-2', 'E-3']) {
      expect(flat(rowOf(dialog, no))).not.toContain(locale === 'en' ? 'Warning' : 'Hoiatus');
    }
  });
});

describe('CW91 a refused plan shows its refusal only', () => {
  it('no warning count, no warning on the earlier step’s row', async () => {
    // [SCENARIO] CW91 (decision 12)
    const refusal: TypedError = { code: 'payment.amount-invalid', message: 'The amount must be positive.', field: 'amount', rule: 'positive-amount', suggestion: null };
    const planClient = plans((plan) => {
      const list = steps(plan, [0]);
      list[2] = { ...list[2]!, succeeded: false, errors: [refusal], warnings: [] };
      return { succeeded: false, committed: false, steps: list, errors: [refusal], warnings: [rateWarning] };
    });
    const { user } = render(planClient);

    const dialog = await simulate(user);

    await waitFor(() => expect(flat(dialog)).toContain('E-3:'));
    const text = flat(dialog);
    expect(text).not.toContain(rateText.en);
    expect(text).not.toMatch(/\d+ warnings? — check/);
    expect(text).not.toContain('With warnings:');
  });
});
