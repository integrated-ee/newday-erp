import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen, waitFor } from '@testing-library/react';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { CommandMeta } from '../contracts/types';
import { describedByText, fakeClient, refused } from '../test/fixtures';
import { renderIn } from '../test/render';
import { FormRenderer } from './FormRenderer';
import type { ViewDefinition } from './viewDefinition';

// #468, on the real contracts/ui-metadata.json. After orders O1 (#139) a purchase line's `account` is optional in the
// shared line contract, because a line matched to a receipt takes its accounts from the order setup. The forms then
// stopped marking Account as required, though the server refuses an unmatched line without one. Wanted:
//   - account is required unless `receiptNo` is set (a conditional-required rule in the contract or the UI): the form
//     marks it required on an unmatched line, and on submit marks it "Required." with the other empty required fields
//     (F30), and does neither on a matched line;
//   - the standalone credit memo does not show the Receipt no. and Receipt line no. cells, which it always refuses
//     (purchase.receipt-matching-unavailable); the purchase invoice keeps them.
// The rule must reach the browser through the metadata (design rule 5), so these tests use the real metadata only.
// The server is scripted to refuse an unrelated field (the posting date), so the form stays and any "Required." on
// Account comes from the form, not from the server.

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));

function command(name: string): CommandMeta {
  const c = catalog.commands.find((x) => x.name === name);
  if (!c) throw new Error(`the real metadata has no command ${name}`);
  return c;
}

const invoice = () => command('purchase.post-invoice');
const memo = () => command('purchase.post-standalone-credit-memo');

/** The layout of the shipped view purchase.standalone-credit-memo (SCM70): its sections, no hints. */
const memoView: ViewDefinition = {
  id: 'purchase.standalone-credit-memo',
  version: 1,
  kind: 'form',
  title: { en: 'New purchase credit memo', et: 'Uus ostu kreeditarve' },
  command: 'purchase.post-standalone-credit-memo',
  sections: [
    { id: 'header', columns: 2, fields: [{ field: 'vendorId' }, { field: 'vendorCreditMemoNo' }, { field: 'currency' }, { field: 'documentDate' }, { field: 'postingDate' }, { field: 'originalInvoiceNo' }, { field: 'originalInvoiceDate' }] },
    { id: 'lines', columns: 1, fields: [{ field: 'lines' }] },
  ],
};

const header = { vendorId: { id: 'v-1', label: 'Paber AS' }, documentDate: '2026-11-03', postingDate: '2026-11-05', currency: 'EUR' };
const plainLine = { description: 'Paper', quantity: '10', unitPrice: '5.00', taxCategory: 'STANDARD' };
const matchedLine = { ...plainLine, receiptNo: 'PR-1', receiptLineNo: '1' };

function render(cmd: CommandMeta, values: Record<string, unknown>, view?: ViewDefinition) {
  const client = fakeClient();
  client.execute.mockResolvedValue(refused({ code: 'period.closed', message: 'The posting date is in a closed period.', field: 'postingDate', rule: 'period-open' }));
  const utils = renderIn(
    <FormRenderer command={cmd} {...(view ? { view } : {})} client={client} companyId="co-1" width={1280} currency="EUR" simulateDelay={0} initialValues={values} />,
  );
  return { client, ...utils };
}

const escape = (text: string) => text.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
/** A line cell, named "<column>, Line <n>" (the case of "line" is not what is tested). */
const cellName = (label: string, line: number) => new RegExp(`^${escape(label)}, line ${line}$`, 'i');
const cell = (label: string, line = 1) => screen.getByRole('combobox', { name: cellName(label, line) });
const textCell = (label: string, line = 1) => screen.getByLabelText(cellName(label, line));

async function submit(client: ReturnType<typeof fakeClient>, button: string) {
  await screen.findByRole('button', { name: button });
  screen.getByRole('button', { name: button }).click();
  await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
}

describe('#468 purchase invoice: Account is required unless the line names a receipt', () => {
  const button = () => invoice().label.en!;

  it('an unmatched line: Account is marked required like Description', () => {
    render(invoice(), { ...header, vendorInvoiceNo: 'P-77', lines: [plainLine] });

    expect(textCell('Description')).toHaveAttribute('aria-required', 'true');
    expect(cell('Account')).toHaveAttribute('aria-required', 'true');
  });

  it('an unmatched line without an account: on submit Account is "Required." (the server only refused the posting date)', async () => {
    const { client } = render(invoice(), { ...header, vendorInvoiceNo: 'P-77', lines: [plainLine] });

    await submit(client, button());

    await waitFor(() => expect(cell('Account')).toHaveAttribute('aria-invalid', 'true'));
    expect(describedByText(cell('Account'))).toContain('Required.');
  });

  it('control: a line matched to a receipt: Account is not required and not marked on submit', async () => {
    const { client } = render(invoice(), { ...header, vendorInvoiceNo: 'P-77', lines: [matchedLine] });

    expect(cell('Account')).not.toHaveAttribute('aria-required', 'true');
    await submit(client, button());

    await waitFor(() => expect(screen.getByLabelText(/^Posting date/)).toHaveAttribute('aria-invalid', 'true'));
    expect(cell('Account')).not.toHaveAttribute('aria-invalid', 'true');
    expect(describedByText(cell('Account'))).not.toContain('Required.');
  });

  it('two lines: only the unmatched one is marked', async () => {
    const { client } = render(invoice(), { ...header, vendorInvoiceNo: 'P-77', lines: [matchedLine, plainLine] });

    await submit(client, button());

    await waitFor(() => expect(cell('Account', 2)).toHaveAttribute('aria-invalid', 'true'));
    expect(cell('Account', 1)).not.toHaveAttribute('aria-invalid', 'true');
  });

  it('control: the purchase invoice keeps its Receipt no. and Receipt line no. cells', () => {
    render(invoice(), { ...header, vendorInvoiceNo: 'P-77', lines: [plainLine] });

    expect(screen.getAllByLabelText(cellName('Receipt no.', 1)).length).toBeGreaterThan(0);
    expect(screen.getAllByLabelText(cellName('Receipt line no.', 1)).length).toBeGreaterThan(0);
  });
});

describe('#468 standalone purchase credit memo', () => {
  it.each([
    ['the generated form', undefined],
    ['the SCM70 layout', memoView],
  ])('%s shows no Receipt no. or Receipt line no. cells', (_, view) => {
    render(memo(), { ...header, vendorCreditMemoNo: 'CM-9', lines: [plainLine] }, view);

    expect(textCell('Description')).toBeInTheDocument();
    expect(screen.queryAllByLabelText(/^Receipt no\./)).toEqual([]);
    expect(screen.queryAllByLabelText(/^Receipt line no\./)).toEqual([]);
    expect(screen.queryAllByRole('columnheader', { name: /^Receipt (line )?no\./ })).toEqual([]);
  });

  it('a line without an account: Account is required, and on submit "Required."', async () => {
    const { client } = render(memo(), { ...header, vendorCreditMemoNo: 'CM-9', lines: [plainLine] }, memoView);

    expect(cell('Account')).toHaveAttribute('aria-required', 'true');
    await submit(client, memo().label.en!);

    await waitFor(() => expect(cell('Account')).toHaveAttribute('aria-invalid', 'true'));
    expect(describedByText(cell('Account'))).toContain('Required.');
  });
});
