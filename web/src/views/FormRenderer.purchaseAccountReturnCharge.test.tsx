import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen, waitFor } from '@testing-library/react';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { CommandMeta } from '../contracts/types';
import { describedByText, fakeClient, refused } from '../test/fixtures';
import { renderIn } from '../test/render';
import { FormRenderer } from './FormRenderer';

// #468 (orchestrator answer 11), on the real contracts/ui-metadata.json: besides a receipt, a purchase line needs no
// account when it credits a return (`returnShipmentNo`, `returnLineNo`) or charges a receipt (`chargeReceiptNo`,
// `chargeReceiptLineNo`), as the handlers decide (PurchaseInvoiceHandlers: matched, return and charge lines take their
// accounts from the setup). The account's `requiredUnless` names all six members, so the form neither marks Account
// required nor says "Required." on such a line. The server is scripted to refuse the posting date only, so the form
// stays and any "Required." on Account comes from the form.

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));

function command(name: string): CommandMeta {
  const c = catalog.commands.find((x) => x.name === name);
  if (!c) throw new Error(`the real metadata has no command ${name}`);
  return c;
}

const invoice = () => command('purchase.post-invoice');
const memo = () => command('purchase.post-standalone-credit-memo');

const header = { vendorId: { id: 'v-1', label: 'Paber AS' }, documentDate: '2026-11-03', postingDate: '2026-11-05', currency: 'EUR' };
const plainLine = { description: 'Paper', quantity: '10', unitPrice: '5.00', taxCategory: 'STANDARD' };
const returnLine = { ...plainLine, returnShipmentNo: 'PRS-1', returnLineNo: '1' };
const chargeLine = { ...plainLine, description: 'Freight', chargeReceiptNo: 'PR-1', chargeReceiptLineNo: '1' };

function render(cmd: CommandMeta, values: Record<string, unknown>) {
  const client = fakeClient();
  client.execute.mockResolvedValue(refused({ code: 'period.closed', message: 'The posting date is in a closed period.', field: 'postingDate', rule: 'period-open' }));
  const utils = renderIn(<FormRenderer command={cmd} client={client} companyId="co-1" width={1280} currency="EUR" simulateDelay={0} initialValues={values} />);
  return { client, ...utils };
}

const escape = (text: string) => text.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
const cellName = (label: string, line: number) => new RegExp(`^${escape(label)}, line ${line}$`, 'i');
const account = (line = 1) => screen.getByRole('combobox', { name: cellName('Account', line) });

async function submit(client: ReturnType<typeof fakeClient>, button: string) {
  await screen.findByRole('button', { name: button });
  screen.getByRole('button', { name: button }).click();
  await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
}

describe.each([
  ['purchase invoice', invoice, { vendorInvoiceNo: 'P-77' }],
  ['standalone purchase credit memo', memo, { vendorCreditMemoNo: 'CM-9' }],
])('#468 %s: no account is needed on a return or a charge line', (_, cmd, documentNo) => {
  it.each([
    ['a line crediting a return (returnShipmentNo)', returnLine],
    ['a line charging a receipt (chargeReceiptNo)', chargeLine],
  ])('%s: Account is not required, and not marked on submit', async (_line, line) => {
    const { client } = render(cmd(), { ...header, ...documentNo, lines: [line] });

    expect(account()).not.toHaveAttribute('aria-required', 'true');
    await submit(client, cmd().label.en!);

    await waitFor(() => expect(screen.getByLabelText(/^Posting date/)).toHaveAttribute('aria-invalid', 'true'));
    expect(account()).not.toHaveAttribute('aria-invalid', 'true');
    expect(describedByText(account())).not.toContain('Required.');
  });

  it('a charge line beside an unmatched one: only the unmatched line is marked', async () => {
    const { client } = render(cmd(), { ...header, ...documentNo, lines: [chargeLine, plainLine] });

    await submit(client, cmd().label.en!);

    await waitFor(() => expect(account(2)).toHaveAttribute('aria-invalid', 'true'));
    expect(account(1)).not.toHaveAttribute('aria-invalid', 'true');
  });
});

describe('#468 the requirement follows what the line names as it is typed', () => {
  it('typing a charge receipt number lifts Account\'s requirement; clearing it brings it back', async () => {
    const { user } = render(invoice(), { ...header, vendorInvoiceNo: 'P-77', lines: [plainLine] });
    expect(account()).toHaveAttribute('aria-required', 'true');

    const charge = screen.getByLabelText(cellName('Charge to receipt no.', 1));
    await user.type(charge, 'PR-1');
    await waitFor(() => expect(account()).not.toHaveAttribute('aria-required', 'true'));

    await user.clear(charge);
    await waitFor(() => expect(account()).toHaveAttribute('aria-required', 'true'));
  });
});
