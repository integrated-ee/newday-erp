import { act, fireEvent, screen, waitFor, within } from '@testing-library/react';
import type { Locale } from '../contracts/types';
import { describedByText, fakeClient, refused, result } from '../test/fixtures';
import { generalJournalView } from '../test/generalJournalFixtures';
import { givenPhone } from '../test/phone';
import { renderIn } from '../test/render';
import { realCatalog } from '../test/vatReturnPages';
import { CheckboxGroupWidget } from '../widgets/ListWidgets';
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
/** As the product's own: two sections with the name of their list, and one with a name for two lists. */
const projectView: ViewDefinition = {
  id: 'project.create',
  version: 1,
  kind: 'form',
  title: { en: 'New project', et: 'Uus projekt' },
  command: 'project.create',
  sections: [
    { id: 'project', columns: 2, fields: ['projectCode', 'name', 'customerId', 'billingMethod', 'productGroup', 'taxCategory'].map((field) => ({ field })) },
    { id: 'tasks', title: { en: 'Tasks', et: 'Ülesanded' }, columns: 1, fields: [{ field: 'tasks' }] },
    { id: 'plan', title: { en: 'Billing plan', et: 'Arveldusplaan' }, columns: 1, fields: [{ field: 'billingPlan' }] },
    { id: 'prices', title: { en: 'Prices and dimensions', et: 'Hinnad ja dimensioonid' }, columns: 1, fields: [{ field: 'resourcePrices' }, { field: 'dimensions' }] },
  ],
};
const VIEWS: Record<string, ViewDefinition> = { 'sales.post-invoice': invoiceView, 'journal.post': generalJournalView, 'project.create': projectView };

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
const fewer = (n: number) => screen.getByRole('button', { name: `Fewer line fields, Line ${n}` });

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

it('F35: the button stays while its card is open, and gives the cursor to the title of the card when there is nothing to hide', async () => {
  const user = await invoice({ ...typed('Consulting'), shipmentNo: { id: 'SH-1', label: 'SH-1' } });
  await user.click(more(1));
  // With this value a single cell is left, which no button hides.
  await user.type(screen.getByLabelText('Supply date, Line 1'), '2026-11-03');
  await user.tab();
  expect(fewer(1)).toHaveFocus();
  await user.keyboard('{Enter}');
  expect(screen.queryByRole('button', { name: /line fields/ })).toBeNull();
  expect(names(card(1)).slice(5)).toEqual(['Shipment no.', 'Shipment line no.', 'Supply date']);
  expect(within(card(1)).getByRole('heading')).toHaveFocus();
});

it('F35: what is being typed is kept when the button is pressed and the cursor stays in the field, as in Safari', async () => {
  const user = await invoice(typed('Consulting'));
  await user.click(more(1));
  await user.type(screen.getByLabelText('Supply date, Line 1'), '2026-11-03');
  fireEvent.click(fewer(1));
  expect(screen.getByLabelText('Supply date, Line 1')).toHaveValue('2026-11-03');
  expect(names(card(1))).not.toContain('Shipment no.');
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

it('F37: so does one in the attributes of a lot; and what is no number there stays in view, and nothing is sent', async () => {
  const client = fakeClient();
  client.execute.mockResolvedValue(refused({ code: 'inventory.lot-attribute-invalid', message: 'The length is not possible.', field: 'lines[0].lotAttributes.length', rule: 'lot-attribute' }));
  const user = await given('stock.post-receipt', { lines: [{ quantity: '5' }] }, { client });
  const post = screen.getAllByRole('button', { name: /^Post/ })[0]!;
  await user.click(more(1));
  await user.type(screen.getByLabelText('Lot attributes: Width (mm), Line 1'), '12x');
  await user.click(fewer(1));
  const width = screen.getByLabelText('Lot attributes: Width (mm), Line 1');
  expect(width).toHaveValue('12x');
  expect(describedByText(width)).toContain('Enter a number.');
  await user.click(post);
  await waitFor(() => expect(width).toHaveFocus());
  expect(client.execute).not.toHaveBeenCalled();
  await user.clear(width);
  await user.click(post);
  expect(describedByText(await screen.findByLabelText('Lot attributes: Length, Line 1'))).toContain('The length is not possible.');
  expect(names(card(1))).not.toContain('Lot attributes: Weight (kg)');
});

it('F38: a purchase invoice', async () => {
  const user = await given('purchase.post-invoice', { lines: [{}] });
  const inView = ['Description', 'Quantity', 'Unit price', 'Account', 'Tax category'];
  const all = () => names(card(1)).map((name) => name!.replace(/[*]|EUR/g, ''));
  expect(all()).toEqual(inView);
  await user.click(more(1));
  const receipt = ['Receipt no.', 'Receipt line no.', 'Return no.', 'Return line no.', 'Charge to receipt no.', 'Charge to receipt line no.'];
  expect(all()).toEqual([...inView, 'Product posting group', ...receipt]);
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

it.each([
  ['a card shows only behind its button, and no column has', 'sales.post-invoice', 'Supply date, Line 1', true],
  ['the table shows, and a card only behind its button', 'purchase.create-order', 'Expected date, Line 1', false],
])('F43: so does what is being typed in a cell that %s', async (_, command, name, onCard) => {
  phone.turn(onCard);
  const user = await given(command, { ...header, lines: [typed('Consulting')] });
  if (onCard) await user.click(more(1));
  const date = screen.getByLabelText(name);
  await user.type(date, '2026-1');
  for (const turned of [!onCard, onCard]) {
    phone.turn(turned);
    expect(screen.getByLabelText(name)).toBe(date);
    expect(date).toHaveFocus();
    expect(date).toHaveValue('2026-1');
  }
});

/** The headings in a list of lines; a section with its name is a group too, around it. */
const headings = (list: string) => within(screen.getAllByRole('group', { name: list }).at(-1)!).getAllByRole('heading').map((heading) => `${heading.tagName} ${heading.textContent}`);

it('F51: in a form with several lists each has its name above its cards', async () => {
  await given('bom.save-version', { lines: [{}], outputs: [{}] });
  for (const name of ['Lines', 'Outputs']) expect(headings(name)).toEqual([`H2 ${name}`, 'H3 Line 1']);
});

it('F51: but not a second time under a section with the same name', async () => {
  await given('project.create', { tasks: [{}], billingPlan: [{}], resourcePrices: [{}], dimensions: [{}] });
  for (const name of ['Tasks', 'Billing plan']) expect(headings(name)).toEqual(['H2 Line 1']);
  for (const name of ['Resource prices', 'Dimensions']) expect(headings(name)).toEqual([`H2 ${name}`, 'H3 Line 1']);
});

it('F44: a group of check boxes on a card says of which line it is; no line has one yet', () => {
  renderIn(<CheckboxGroupWidget id="days" label="Days, Line 1" labelHidden=", Line 1" options={[{ value: 'mon', label: 'Monday' }]} value={[]} onChange={() => {}} />);
  expect(screen.getByRole('group', { name: 'Days, Line 1' })).toHaveTextContent('Monday');
  expect(screen.getByText('Days')).toBeInTheDocument();
});
