import { act, screen, waitFor, within } from '@testing-library/react';
import type { Locale } from '../contracts/types';
import { describedByText, fakeClient, refused, result } from '../test/fixtures';
import { generalJournalView } from '../test/generalJournalFixtures';
import { givenPhone } from '../test/phone';
import { renderIn } from '../test/render';
import { realCatalog } from '../test/vatReturnPages';
import { FormRenderer } from './FormRenderer';
import type { ViewDefinition } from './viewDefinition';

// Spec docs/specs/form-usability.md section 7 (#950), written with the implementation: on a phone each line of a form is a card.
// The commands are the contract's. What the cards look like is measured in e2e/line-cards.spec.ts.

const invoiceView: ViewDefinition = {
  id: 'sales.invoice',
  version: 1,
  kind: 'form',
  title: { en: 'New sales invoice', et: 'Uus müügiarve' },
  command: 'sales.post-invoice',
  preview: 'journal-lines',
  sections: [
    { id: 'header', columns: 3, fields: [{ field: 'customerId' }, { field: 'postingDate' }, { field: 'currency' }] },
    { id: 'lines', title: { en: 'Invoice lines', et: 'Arve read' }, columns: 1, fields: [{ field: 'lines' }] },
  ],
  fieldHints: { 'lines[].unitPrice': { currencyField: 'currency' } },
};
const VIEWS: Record<string, ViewDefinition> = { 'sales.post-invoice': invoiceView, 'journal.post': generalJournalView };

const typed = (description: string) => ({ description, quantity: '3', unitPrice: '100.00', productGroup: 'SERVICES' });
const header = { customerId: { id: 'cust-1', label: 'Põhja Puit OÜ' }, postingDate: '2026-11-05', currency: 'EUR' };

/** What the simulation says the lines come to. */
const amounting = (...amounts: string[]) =>
  result({ status: 'simulated', events: [{ type: 'sales.invoice-posted', data: { lines: amounts.map((amount, i) => ({ lineNo: i + 1, amount })) } }], journalLines: [] });

async function given(command: string, values: Record<string, unknown>, { client = fakeClient(), locale = 'en' as Locale } = {}) {
  const { user } = renderIn(
    <FormRenderer
      companyId="co-1"
      width={320}
      currency="EUR"
      simulateDelay={0}
      command={realCatalog.commands.find(({ name }) => name === command)!}
      view={VIEWS[command]}
      initialValues={values}
      client={client}
      simulateOnOpen
    />,
    locale,
  );
  await act(() => new Promise((resolve) => setTimeout(resolve, 30)));
  return user;
}
const invoice = (...lines: object[]) => given('sales.post-invoice', { ...header, lines });

const card = (n: number) => screen.getByRole('group', { name: `Line ${n}` });
/** The fields in view on a card, as a person reads their names. */
const names = (of: HTMLElement) => [...of.querySelectorAll('.field-label-row')].map((row) => row.textContent);
const more = (n: number) => screen.getByRole('button', { name: `More line fields, Line ${n}` });

let phone: ReturnType<typeof givenPhone>;
beforeEach(() => {
  phone = givenPhone();
});
afterEach(() => vi.unstubAllGlobals());

it('F33, F44: a card has the first cells by their names, each with its line for a screen reader; no table is announced', async () => {
  await invoice({});
  expect(names(card(1))).toEqual(['Description*', 'Quantity*', 'Unit price*EUR', 'Product posting group*', 'Tax category']);
  expect(within(card(1)).getByRole('heading', { name: 'Line 1' })).toBeInTheDocument();
  expect(within(card(1)).getByRole('textbox', { name: 'Description, Line 1' })).toBeInTheDocument();
  expect(within(card(1)).getByRole('textbox', { name: 'Unit price, Line 1' })).toHaveAccessibleDescription('EUR');
  expect(more(1)).toHaveAttribute('aria-expanded', 'false');
  expect(screen.queryByRole('table', { name: 'Lines' })).toBeNull();
  expect(screen.queryAllByRole('columnheader')).toEqual([]);
});

it('F33 in Estonian', async () => {
  await given('sales.post-invoice', { ...header, lines: [{}] }, { locale: 'et' });
  const line = screen.getByRole('group', { name: 'Rida 1' });
  expect(names(line)).toEqual(['Kirjeldus*', 'Kogus*', 'Ühikuhind*EUR', 'Toote konteerimisgrupp*', 'Maksukategooria']);
  expect(within(line).getByRole('button', { name: 'Rohkem reavälju, Rida 1' })).toBeInTheDocument();
});

it('F34: the amount stands on the card once the simulation gives it', async () => {
  const client = fakeClient();
  client.simulate.mockResolvedValue(amounting('300.00', '20.00'));
  await given('sales.post-invoice', { ...header, lines: [typed('Consulting'), typed('Travel')] }, { client });
  await waitFor(() => expect(card(1)).toHaveTextContent(/Amount 300\.00$/));
  expect(card(2)).toHaveTextContent(/Amount 20\.00$/);
});

it('F34: before that, no card speaks of an amount', async () => {
  await invoice({});
  expect(card(1)).not.toHaveTextContent('Amount');
});

it('F35: the button shows and hides the other cells of its own line; one that got a value stays', async () => {
  const user = await invoice(typed('Consulting'), typed('Travel'));
  const before = names(card(1));
  await user.click(more(1));
  expect(names(card(1))).toEqual([...before.slice(0, 5), 'Shipment no.', 'Shipment line no.', 'Supply date']);
  expect(names(card(2))).toEqual(before);
  await user.type(screen.getByLabelText('Supply date, Line 1'), '2026-11-03');
  await user.click(screen.getByRole('button', { name: 'Fewer line fields, Line 1' }));
  expect(names(card(1))).toEqual([...before, 'Supply date']);
  expect(more(1)).toHaveFocus();
});

it('F36: a cell that has a value is in view, and stays when it is emptied', async () => {
  const user = await invoice({ ...typed('Consulting'), supplyDate: '2026-11-03' });
  const date = screen.getByLabelText('Supply date, Line 1');
  await user.clear(date);
  await user.tab();
  expect(screen.getByLabelText('Supply date, Line 1')).toBe(date);
  expect(names(card(1))).not.toContain('Shipment no.');
});

it('F37: a mistake that the server finds in a cell brings it into view, with the cursor', async () => {
  const client = fakeClient();
  client.execute.mockResolvedValue(refused({ code: 'sales.shipment-not-found', message: 'Shipment SH-9 does not exist.', field: 'lines[1].shipmentNo', rule: 'shipment' }));
  const user = await given('sales.post-invoice', { ...header, lines: [typed('Consulting'), typed('Travel')] }, { client });
  await user.click(screen.getByRole('button', { name: 'Post sales invoice' }));
  const shipment = await screen.findByRole('combobox', { name: 'Shipment no., Line 2' });
  expect(describedByText(shipment)).toContain('Shipment SH-9 does not exist.');
  await waitFor(() => expect(shipment).toHaveFocus());
  expect(names(card(1))).not.toContain('Shipment no.');
});

it('F38: a purchase invoice', async () => {
  const user = await given('purchase.post-invoice', { lines: [{}] });
  const inView = names(card(1)).map((name) => name!.replace(/[*]|EUR/g, ''));
  expect(inView).toEqual(['Description', 'Quantity', 'Unit price', 'Account', 'Tax category']);
  await user.click(more(1));
  expect(names(card(1)).length).toBeGreaterThan(inView.length + 5);
});

it('F39: a journal has all its cells in view, without a button, and its totals under the cards', async () => {
  await given('journal.post', { postingDate: '2026-11-30', lines: [{}, {}] });
  expect(names(card(2)).map((name) => name!.replace(/[*]|EUR/g, ''))).toEqual(['Account', 'Debit', 'Credit', 'Description']);
  expect(screen.queryByRole('button', { name: /line fields/ })).toBeNull();
  expect(card(2).compareDocumentPosition(screen.getByText('Difference')) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
});

it('F40: Enter and Tab go through the cells in view, then to the button and the next card; the trash button is no Tab stop', async () => {
  const user = await invoice(typed('Consulting'), typed('Travel'));
  await user.click(screen.getByLabelText('Quantity, Line 1'));
  await user.keyboard('{Enter}');
  expect(screen.getByLabelText('Unit price, Line 1')).toHaveFocus();
  await user.tab();
  await user.tab();
  expect(screen.getByLabelText('Tax category, Line 1')).toHaveFocus();
  await user.tab();
  expect(more(1)).toHaveFocus();
  await user.tab();
  expect(screen.getByLabelText('Description, Line 2')).toHaveFocus();
  await user.keyboard('{Control>}{Delete}{/Control}');
  await waitFor(() => expect(screen.queryByRole('group', { name: 'Line 2' })).toBeNull());
  expect(screen.getByLabelText('Description, Line 1')).toHaveFocus();
});

it('F41, F42: a new card has the cursor; a removed one gives it to the card that took its place, and the last one to the button', async () => {
  const user = await invoice(typed('Consulting'), typed('Travel'));
  await user.click(screen.getByRole('button', { name: 'Add line' }));
  await waitFor(() => expect(screen.getByLabelText('Description, Line 3')).toHaveFocus());
  await user.click(screen.getByRole('button', { name: 'Remove line 1' }));
  await waitFor(() => expect(screen.getByLabelText('Description, Line 1')).toHaveValue('Travel'));
  expect(screen.getByLabelText('Description, Line 1')).toHaveFocus();
  for (const n of [2, 1]) await user.click(screen.getByRole('button', { name: `Remove line ${n}` }));
  await waitFor(() => expect(screen.getByText('No lines yet.')).toBeInTheDocument());
  expect(screen.getByRole('button', { name: 'Add line' })).toHaveFocus();
});

it('F43: turning the phone keeps the values, text that is no number with its message, and the cursor', async () => {
  const user = await invoice({ ...typed('Consulting'), quantity: '' });
  await user.type(screen.getByLabelText('Quantity, Line 1'), '12x');
  await user.click(screen.getByLabelText('Unit price, Line 1'));
  const same = () => {
    const quantity = screen.getByLabelText('Quantity, Line 1');
    expect(quantity).toHaveValue('12x');
    expect(describedByText(quantity)).toContain('Enter a number.');
    expect(screen.getByLabelText('Description, Line 1')).toHaveValue('Consulting');
    expect(screen.getByLabelText('Unit price, Line 1')).toHaveFocus();
  };
  same();
  phone.turn(false);
  expect(screen.getAllByRole('columnheader').length).toBeGreaterThan(5);
  expect(screen.queryByRole('group', { name: 'Line 1' })).toBeNull();
  same();
  phone.turn(true);
  expect(card(1)).toBeInTheDocument();
  same();
});

it('F51: in a form with several lists each has its name above its cards', async () => {
  await given('bom.save-version', { lines: [{}], outputs: [{}] });
  for (const name of ['Lines', 'Outputs']) {
    const list = screen.getByRole('group', { name });
    expect(within(list).getAllByRole('heading').map((heading) => [heading.tagName, heading.textContent])).toEqual([['H2', name], ['H3', 'Line 1']]);
  }
});
