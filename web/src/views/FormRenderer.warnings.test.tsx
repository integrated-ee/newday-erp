import { screen, waitFor } from '@testing-library/react';
import type { CommandMeta, Locale } from '../contracts/types';
import { ServerTextContext } from '../i18n/serverText';
import { customerCreate, fakeClient, result } from '../test/fixtures';
import { renderIn } from '../test/render';
import {
  duplicateNextStep,
  flat,
  rateText,
  rateWarning,
  realCommand,
  realMessages,
  registrationDuplicate,
  registrationDuplicateText,
  vatDuplicate,
  vatDuplicateText,
  warningRegion,
} from '../test/warningFixtures';
import { FormRenderer } from './FormRenderer';
import type { FormRendererProps } from './rendererTypes';
import type { ViewDefinition } from './viewDefinition';

// docs/specs/command-warnings.md section 9 "The form" (#324): the preview of a form lists the simulation's warnings
// (CW70–CW74); a form without a preview never simulates for them (CW75); the result page lists a commit's warnings with
// the field label (CW79–CW82). The texts are the real catalogue's (contracts/ui-metadata.json), quoted exactly.
// CW76–CW78 (the landing) run in the mock e2e (web/e2e/command-warnings.spec.ts).

type Client = ReturnType<typeof fakeClient>;

/** The designed payment form (view payment.receive) with the bank amount, preview journal-lines. */
const receiveView: ViewDefinition = {
  id: 'payment.receive',
  version: 1,
  kind: 'form',
  title: { en: 'Record received payment', et: 'Registreeri laekumine' },
  command: 'payment.record-received',
  preview: 'journal-lines',
  sections: [
    {
      id: 'header',
      columns: 2,
      fields: [
        { field: 'customerId' },
        { field: 'postingDate' },
        { field: 'bankAccount' },
        { field: 'amount' },
        { field: 'currency' },
        { field: 'bankAmount' },
        { field: 'reference' },
      ],
    },
  ],
};

const filled = {
  customerId: { id: 'cust-1', label: 'Acme OÜ' },
  postingDate: '2026-11-05',
  bankAccount: { id: '1020', label: '1020' },
  amount: '100.00',
  currency: 'USD',
  bankAmount: '80.00',
};

const journal = [
  { account: '1020', debit: '80.00', credit: '0', currency: 'EUR' },
  { account: '2300', debit: '0', credit: '80.00', currency: 'EUR' },
];

const amountInvalid = { code: 'payment.amount-invalid', message: 'The amount must be positive.', field: 'amount', rule: 'positive-amount', suggestion: null };

const fixtureUnknown = { code: 'fixture.unknown', message: 'Something to check.', field: null, rule: null, suggestion: null };

function renderForm(client: Client, props: Partial<Omit<FormRendererProps, 'client'>> = {}, locale: Locale = 'en', command: CommandMeta = realCommand('payment.record-received')) {
  return renderIn(
    <ServerTextContext.Provider value={realMessages}>
      <FormRenderer
        companyId="co-1"
        width={1280}
        currency="EUR"
        simulateDelay={0}
        command={command}
        {...(command.name === 'payment.record-received' ? { view: receiveView, initialValues: filled } : {})}
        {...props}
        client={client}
      />
    </ServerTextContext.Provider>,
    locale,
  );
}

/** Leaves a field so the form simulates; waits for the simulation to be asked. */
async function leaveAField(user: ReturnType<typeof renderIn>['user'], client: Client, label: RegExp = /^Payment reference|^Viitenumber/) {
  await user.click(screen.getByRole('textbox', { name: label }));
  await user.tab();
  await waitFor(() => expect(client.simulate).toHaveBeenCalled());
}

describe('CW70–CW74 the preview lists the simulation’s warnings', () => {
  it('CW70 English: Warnings, Warning and the field label before the text, above the number and the journal lines; no next step; the button stays enabled', async () => {
    // [SCENARIO] CW70
    const client = fakeClient();
    client.simulate.mockResolvedValue(result({ status: 'simulated', journalLines: journal, numbers: [{ series: 'PR', number: 'PR-1', preview: true }], warnings: [rateWarning] }));
    const { user, container } = renderForm(client);

    await leaveAField(user, client);

    await waitFor(() => expect(warningRegion(container, 'Warnings')).toBeDefined());
    const region = warningRegion(container, 'Warnings')!;
    const text = flat(region);
    expect(text).toContain('Warnings');
    expect(text).toContain('Warning');
    expect(text).toContain(`Amount in account currency: ${rateText.en}`);
    expect(text, 'payment.bank-rate-deviates has no next step').not.toMatch(/Check that|Kontrolli/);
    const table = screen.getByRole('table');
    expect(region.compareDocumentPosition(table) & Node.DOCUMENT_POSITION_FOLLOWING, 'the warnings come before the journal lines').toBeTruthy();
    expect(region.compareDocumentPosition(screen.getByText('PR-1')) & Node.DOCUMENT_POSITION_FOLLOWING, 'and before the number').toBeTruthy();
    expect(screen.getByRole('button', { name: 'Record received payment' })).toBeEnabled();
    expect(region.contains(document.activeElement), 'a warning never takes the focus').toBe(false);
  });

  it('CW71 Estonian: Hoiatused, Hoiatus and the Estonian text with the args as sent', async () => {
    // [SCENARIO] CW71
    const client = fakeClient();
    client.simulate.mockResolvedValue(result({ status: 'simulated', journalLines: journal, warnings: [rateWarning] }));
    const { user, container } = renderForm(client, {}, 'et');

    await leaveAField(user, client);

    await waitFor(() => expect(warningRegion(container, 'Hoiatused')).toBeDefined());
    const text = flat(warningRegion(container, 'Hoiatused'));
    expect(text).toContain('Hoiatus');
    expect(text).toContain(`Summa konto valuutas: ${rateText.et}`);
    expect(text).not.toContain(rateText.en);
  });

  it('CW72 a later simulation without warnings removes the list', async () => {
    // [SCENARIO] CW72
    const client = fakeClient();
    client.simulate.mockResolvedValueOnce(result({ status: 'simulated', journalLines: journal, warnings: [rateWarning] }));
    client.simulate.mockResolvedValue(result({ status: 'simulated', journalLines: journal, warnings: [] }));
    const { user, container } = renderForm(client);
    await leaveAField(user, client);
    await waitFor(() => expect(warningRegion(container, 'Warnings')).toBeDefined());

    await user.type(screen.getByRole('textbox', { name: /^Payment reference/ }), 'RF18');
    await user.tab();

    await waitFor(() => expect(client.simulate.mock.calls.length).toBeGreaterThanOrEqual(2));
    await waitFor(() => expect(screen.queryByText(rateText.en, { exact: false })).not.toBeInTheDocument());
    expect(container.querySelector('.notice.notice-warning')).toBeNull();
  });

  it('CW73 a refused simulation shows the refusal only, never the warnings its step carried', async () => {
    // [SCENARIO] CW73 (decision 12)
    const client = fakeClient();
    client.simulate.mockResolvedValue(result({ status: 'refused', errors: [amountInvalid], warnings: [rateWarning] }));
    const { user, container } = renderForm(client);

    await leaveAField(user, client);

    expect(await screen.findByText('Would be refused')).toBeInTheDocument();
    expect(screen.queryByText(rateText.en, { exact: false })).not.toBeInTheDocument();
    expect(container.querySelector('.notice.notice-warning')).toBeNull();
    expect(warningRegion(container, 'Warnings')).toBeUndefined();
  });

  it.each(['en', 'et'] as const)('CW74 a code without catalogue text shows its message as sent, without a next step (%s)', async (locale) => {
    // [SCENARIO] CW74 (decision 13)
    const client = fakeClient();
    client.simulate.mockResolvedValue(result({ status: 'simulated', journalLines: journal, warnings: [fixtureUnknown] }));
    const { user, container } = renderForm(client, {}, locale);

    await leaveAField(user, client);

    const heading = locale === 'en' ? 'Warnings' : 'Hoiatused';
    await waitFor(() => expect(warningRegion(container, heading)).toBeDefined());
    const text = flat(warningRegion(container, heading));
    expect(text).toContain('Something to check.');
    expect(text, 'no field, so no label').not.toContain(': Something to check.');
  });
});

describe('CW75 a form without a preview does not simulate for warnings', () => {
  it('filling in the VAT number sends no simulation', async () => {
    // [SCENARIO] CW75 (decision 9)
    const client = fakeClient();
    const { user } = renderForm(client, {}, 'en', customerCreate);

    await user.type(screen.getByRole('textbox', { name: /^Name/ }), 'Saare Kala OÜ');
    await user.type(screen.getByRole('textbox', { name: /^VAT number/ }), 'EE100293847');
    await user.tab();

    expect(client.simulate).not.toHaveBeenCalled();
  });
});

describe('CW79–CW82 the result page lists the commit’s warnings', () => {
  it('CW79 a committed payment without a record event: Done, the number, then the warning with its field label', async () => {
    // [SCENARIO] CW79
    const client = fakeClient();
    client.simulate.mockResolvedValue(result({ status: 'simulated', journalLines: journal }));
    client.execute.mockResolvedValue(result({ status: 'committed', numbers: [{ series: 'PR', number: 'PR-1', preview: false }], warnings: [rateWarning] }));
    const { user, container } = renderForm(client);

    await user.click(screen.getByRole('button', { name: 'Record received payment' }));

    expect(await screen.findByText('Done')).toBeInTheDocument();
    await waitFor(() => expect(warningRegion(container, 'Warnings')).toBeDefined());
    const region = warningRegion(container, 'Warnings')!;
    expect(flat(region)).toContain(`Amount in account currency: ${rateText.en}`);
    expect(screen.getByText('Done').compareDocumentPosition(region) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(screen.getAllByText(/PR-1/).length).toBeGreaterThan(0);
  });

  it('CW80 a two-step result: both warnings in step order, each once, each with its field label and next step', async () => {
    // [SCENARIO] CW80
    const client = fakeClient();
    const vat = vatDuplicate('C-0001');
    const registration = registrationDuplicate('C-0001');
    client.execute.mockResolvedValue(result({ status: 'committed', warnings: [vat, registration] }));
    const { user, container } = renderForm(client, { initialValues: { name: 'Saare Kala OÜ', postingGroup: 'DOMESTIC', vatNumber: 'EE100000001' } }, 'en', customerCreate);

    await user.click(screen.getByRole('button', { name: 'Create customer' }));

    await waitFor(() => expect(warningRegion(container, 'Warnings')).toBeDefined());
    const text = flat(warningRegion(container, 'Warnings'));
    const first = `VAT number: ${vatDuplicateText.en('C-0001')}`;
    const second = `Registration number: ${registrationDuplicateText.en('C-0001')}`;
    expect(text).toContain(first);
    expect(text).toContain(second);
    expect(text.indexOf(first)).toBeLessThan(text.indexOf(second));
    expect(text.split(vatDuplicateText.en('C-0001')).length - 1, 'each once').toBe(1);
    expect(text.split(duplicateNextStep.en).length - 1, 'each with its next step').toBe(2);
  });

  it('CW81 after a lost answer, saving again with the same command id shows the stored warning', async () => {
    // [SCENARIO] CW81: the first answer never arrives; the retry is the server's duplicate with the stored warning.
    const client = fakeClient();
    client.execute.mockRejectedValueOnce(new TypeError('Failed to fetch'));
    client.execute.mockResolvedValueOnce(result({ status: 'committed', warnings: [vatDuplicate('cust-1')] }));
    const { user, container } = renderForm(client, { initialValues: { name: 'Saare Kala OÜ', postingGroup: 'DOMESTIC', vatNumber: 'EE100293847' } }, 'en', customerCreate);

    await user.click(screen.getByRole('button', { name: 'Create customer' }));
    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    await user.click(await screen.findByRole('button', { name: 'Create customer' }));
    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(2));

    const ids = client.execute.mock.calls.map((call) => (call[1] as Record<string, unknown>)['commandId']);
    expect(ids[1], 'the retry uses the same command id').toBe(ids[0]);
    await waitFor(() => expect(warningRegion(container, 'Warnings')).toBeDefined());
    const text = flat(warningRegion(container, 'Warnings'));
    expect(text).toContain(`VAT number: ${vatDuplicateText.en('cust-1')}`);
    expect(text).toContain(duplicateNextStep.en);
  });

  it('CW82 a commit without warnings shows no warning list anywhere', async () => {
    // [SCENARIO] CW82
    const client = fakeClient();
    client.simulate.mockResolvedValue(result({ status: 'simulated', journalLines: journal }));
    client.execute.mockResolvedValue(result({ status: 'committed', numbers: [{ series: 'PR', number: 'PR-1', preview: false }] }));
    const { user, container } = renderForm(client);

    await user.click(screen.getByRole('button', { name: 'Record received payment' }));

    expect(await screen.findByText('Done')).toBeInTheDocument();
    expect(container.querySelector('.notice.notice-warning')).toBeNull();
    expect(screen.queryByText('Warnings')).not.toBeInTheDocument();
  });
});
