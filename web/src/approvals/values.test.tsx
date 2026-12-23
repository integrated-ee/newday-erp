import { MemoryRouter } from 'react-router';
import { ExactNumber } from '../api/exactJson';
import type { ContractSchema, Locale, RecordData } from '../contracts/types';
import { cachedResolver, PrincipalProvider } from '../records/principals';
import { COMPANY, SECOND } from '../test/approvalCardPage';
import { renderIn } from '../test/render';
import { realCatalog } from '../test/vatReturnPages';
import { Contracts, type Contract } from './labels';
import { CardContext, CommandFields, Fields, membersOf } from './values';

/*
 * Spec docs/specs/approval-review-card.md, decisions 6 to 8 (#116), written with the implementation: a value of a stored
 * command is read by its contract, and never says more or less than the server wrote.
 */

const contracts = Contracts.of(realCatalog);
const PERSON = '00000000-0000-4000-8000-0000000000aa';
const CUSTOMER = '00000000-0000-4000-8000-0000000011c1';
const described = (properties: Record<string, ContractSchema>, contract: Partial<Contract> = {}): Contract => ({ schema: { properties }, own: true, module: 'sales', command: true, ...contract });

/** The text of an element as a person reads it: a blank that holds a number together is a blank. */
const read = (element: Element) => element.textContent!.replaceAll('\u00A0', ' ');

/** Shows a stored command, or what an event or a record holds, by its contract: its labels with their values, its lines of text, and the rows of its table. */
async function page(value: Record<string, unknown>, contract: Contract, locale: Locale = 'en'): Promise<{ rows: Record<string, string>; lines: string[]; table: string[][] }> {
  const people = cachedResolver(async (id: string) => (id === PERSON ? { id, kind: 'person' as const, name: 'Mari Maasikas', email: 'mari@example.com', onBehalfOf: null } : null));
  const card = {
    catalog: realCatalog,
    contracts,
    records: realCatalog.records ?? [],
    company: COMPANY,
    companies: [COMPANY, SECOND],
    commandLabel: (name: string) => contracts.commandLabel(name, locale),
    readRecord: async (address: string) => (address === `customer/${CUSTOMER}` ? ({ id: CUSTOMER, entity: 'customer', values: { name: 'Põhja Kohvik OÜ' } } as unknown as RecordData) : null),
  };
  const { container, unmount } = renderIn(
    <MemoryRouter>
      <PrincipalProvider resolve={people}>
        <CardContext.Provider value={card}>
          {contract.command ? <CommandFields value={value} contract={contract} /> : <Fields members={membersOf(value, contract.schema, contract, contracts)} />}
        </CardContext.Provider>
      </PrincipalProvider>
    </MemoryRouter>,
    locale,
  );
  await vi.waitFor(() => expect(container).not.toHaveTextContent('…'));
  const all = (selector: string, of: Element = container) => [...of.querySelectorAll(selector)];
  const seen = {
    rows: Object.fromEntries(all('.record-field').map((row) => [read(row.querySelector('dt')!), read(row.querySelector('dd')!)])),
    lines: all('p').map(read),
    table: all('tr').map((row) => all('th, td', row).map(read)),
  };
  unmount();
  return seen;
}

/** Each label with what stands beside it. */
const shown = async (...of: Parameters<typeof page>) => (await page(...of)).rows;

const said = (en: string, more: ContractSchema = {}): ContractSchema => ({ 'x-labels': { en }, ...more });
const maybe = (en: string, more: ContractSchema = {}): ContractSchema => said(en, { type: ['string', 'null'], ...more });
const LEFT_EMPTY = 'Left empty. A value that is there now may be cleared: ';
const NOTHING_TO_CLEAR = { en: 'Left empty: ', et: 'Tühjaks jäetud: ' };

it('numbers: money with two decimals or all it has, a quantity as short as it is, and nothing rounded', async () => {
  const contract = described({
    fee: said('Fee', { type: 'number', 'x-money': true }),
    cost: said('Unit cost', { type: 'number', 'x-money': true, 'x-scale': 6 }),
    quantity: said('Quantity', { type: 'number', 'x-scale': 5 }),
    year: said('Year', { type: 'integer' }),
  });
  const value = { fee: 1200, cost: new ExactNumber('0.123456'), quantity: new ExactNumber('2.50000'), year: 2026, extra: new ExactNumber('1200.00'), huge: new ExactNumber('1.2e30') };
  expect(await shown(value, contract)).toEqual({ Fee: '1,200.00', 'Unit cost': '0.123456', Quantity: '2.5', Year: '2026', extra: '1,200.00', huge: '1.2e30' });
  // A label in English only is the Estonian one of a field of the same name that says the same, when there is one (RVA40).
  expect(await shown({ fee: 1200, quantity: new ExactNumber('2.50000') }, contract, 'et')).toEqual({ Fee: '1 200,00', Kogus: '2,5' });
});

it('a date is written as in the reader\'s language and kept on one line; what is no date is shown as a text', async () => {
  const contract = described({ due: said('Due', { format: 'date' }), at: said('At', { format: 'date-time' }), odd: said('Odd', { format: 'date' }) });
  const value = { due: '2026-11-19', at: '2026-11-19T22:30:00Z', odd: '\u202E2026-11-19' };
  expect(await shown(value, contract)).toEqual({ Due: '2026-11-19', At: '2026-11-20 00:30', Odd: '[U+202E]2026-11-19' });
  expect(await shown(value, contract, 'et')).toEqual({ Due: '19.11.2026', At: '20.11.2026 00:30', Odd: '[U+202E]2026-11-19' });
});

it('the members stand in the order of the contract, and one that it does not know is shown last', async () => {
  const contract = described({ first: said('First'), second: said('Second') });
  expect(Object.keys(await shown({ stray: 'x', second: 'b', first: 'a' }, contract))).toEqual(['First', 'Second', 'stray']);
});

// RVA38: nothing that a command leaves empty goes without a word.
describe('what a command leaves empty', () => {
  const properties = {
    note: maybe('Note'),
    phone: maybe('Phone', { 'x-null-clears': true }),
    address: said('Address', { type: ['object', 'null'], properties: { street: said('Street', { type: 'string' }), city: maybe('City'), region: maybe('Region') } }),
  };

  it('is named in one line under its fields, but for what its contract says is cleared, and for what the contract does not know', async () => {
    const { rows, lines } = await page({ note: null, phone: null, address: null, stray: null }, described(properties));
    expect(rows).toEqual({ Phone: '(empty)', stray: '(empty)' });
    expect(lines).toEqual([`${LEFT_EMPTY}Note, Address`]);
  });

  it('is what is not there too, but for what then keeps its value', async () => {
    const { rows, lines } = await page({ address: { street: 'Pikk 1', region: 'Harju' } }, described(properties));
    expect(rows).toMatchObject({ Street: 'Pikk 1', Region: 'Harju' });
    expect(Object.keys(rows)).not.toContain('Phone');
    expect(lines).toEqual([`${LEFT_EMPTY}Note, Address · City`]);
  });

  it('is told of a command of a partner module as well', async () => {
    const { lines } = await page({ note: null }, described(properties, { own: false, module: 'acme' }));
    expect(lines).toEqual([`${LEFT_EMPTY}Note, Address`]);
  });

  it('is not the version that a change expects, but for a partner module\'s field of that name', async () => {
    const change = { note: maybe('Note'), expectedVersion: maybe('Expected version', { type: ['integer', 'null'] }) };
    for (const value of [{ expectedVersion: null }, {}]) {
      expect((await page(value, described(change))).lines).toEqual([`${LEFT_EMPTY}Note`]);
      expect((await page(value, described(change, { own: false, module: 'acme' }))).lines).toEqual([`${LEFT_EMPTY}Note, Expected version`]);
    }
    expect(await shown({ note: 'a', expectedVersion: 3 }, described(change))).toEqual({ Note: 'a', 'Expected version': '3' });
  });

  it('needs no line when there is nothing', async () => {
    expect((await page({ note: 'a', address: { street: 'Pikk 1', city: 'Tallinn', region: 'Harju' } }, described(properties))).lines).toEqual([]);
  });

  it('is no matter of an event or a record: what is empty there has a row, and what is not there is not missed', async () => {
    const { rows, lines } = await page({ note: null, address: { street: 'Pikk 1', city: null } }, described(properties, { command: false }));
    expect(rows).toMatchObject({ Note: '(empty)', City: '(empty)' });
    expect(Object.keys(rows)).not.toContain('Phone');
    expect(lines).toEqual([]);
  });
});

// RVA39
describe('a table of a list', () => {
  const items: ContractSchema = { properties: { text: said('Text', { type: 'string' }), price: maybe('Price', { type: ['number', 'null'] }), discount: maybe('Discount', { type: ['number', 'null'] }) } };

  it('has a column for each member of a command, and says of every cell without a value that it is empty', async () => {
    const { table, lines } = await page({ lines: [{ text: 'a', price: 1.5, discount: null }, { text: 'b', price: null }] }, described({ lines: said('Lines', { items }) }));
    expect(table).toEqual([['Text', 'Price', 'Discount'], ['a', '1.5', '(empty)'], ['b', '(empty)', '(empty)']]);
    expect(lines).toEqual([]);
  });

  it('has a column for each member that one row of an event has', async () => {
    const { table } = await page({ lines: [{ price: null }, { stray: 'x' }] }, described({ lines: said('Lines', { items }) }, { command: false }));
    expect(table).toEqual([['Price', 'stray'], ['(empty)', '(empty)'], ['(empty)', 'x']]);
  });
});

it('an id is what it stands for: a person, a company, a record with its page; one that nothing knows stays an id', async () => {
  const id = said('Id', { format: 'uuid' });
  const contract = described({
    personId: { ...id, ...said('Person') },
    companyId: { ...id, ...said('Company') },
    customerId: { ...id, ...said('Customer', { 'x-reference': 'customer' }) },
    newId: { ...id, ...said('New customer', { 'x-reference': 'customer', 'x-new-id': true } as ContractSchema) },
    otherId: { ...id, ...said('Other', { 'x-reference': 'customer' }) },
  });
  const other = '00000000-0000-4000-8000-0000000011c2';
  const rows = await shown({ personId: PERSON, companyId: SECOND.id, customerId: CUSTOMER, newId: CUSTOMER, otherId: other }, contract);
  expect(rows).toEqual({ Person: 'Mari Maasikas', Company: 'Second AS', Customer: 'Põhja Kohvik OÜ', 'New customer': CUSTOMER, Other: other });
});

it('the arguments of a step of a schedule are read by the contract of the command they are for', async () => {
  const steps = [{ command: 'customer.update', arguments: { paymentTermsDays: 0, vatNumber: null, name: null } }];
  const { rows, lines, table } = await page({ steps, reason: 'Every month' }, contracts.command('schedule.create'));
  expect(table[1]![0]).toBe('Change customer');
  // As for the command itself: its VAT number is cleared, and what else it leaves empty is named under its own fields.
  expect(rows).toMatchObject({ 'Payment terms (days)': '0', 'VAT number': '(empty)' });
  expect(lines).toEqual([`${LEFT_EMPTY}Name, Posting group, VAT treatment, Blocked, Custom fields`]);
});

// RV25, RVA38: some commands of the product, with what their fields are called.
describe('what the product\'s own commands leave empty', () => {
  it.each([
    ['en', 'Legal name', 'Registration number, VAT number, Address, E-mail, Phone, Website, Bank accounts on documents', LEFT_EMPTY],
    ['et', 'Ärinimi', 'Registrikood, KMKR number, Aadress, E-post, Telefon, Veebileht, Pangakontod dokumentidel', 'Tühjaks jäetud. Praegune väärtus võib kustuda: '],
  ] as const)('company.set-details with a legal name only (%s)', async (locale, name, empty, told) => {
    const nothing = Object.fromEntries(['registrationNumber', 'vatNumber', 'address', 'email', 'phone', 'website', 'bankAccounts'].map((member) => [member, null]));
    for (const value of [{ legalName: 'Kask OÜ', ...nothing, expectedVersion: null }, { legalName: 'Kask OÜ' }]) {
      const { rows, lines } = await page(value, contracts.command('company.set-details'), locale);
      expect(rows).toMatchObject({ [name]: 'Kask OÜ' });
      expect(lines).toEqual([`${told}${empty}`]);
    }
  });

  it('company.set-details with an address that has a street only', async () => {
    const rest = { registrationNumber: '10137025', vatNumber: 'EE100137025', email: 'a@example.com', phone: '1', website: 'example.com', bankAccounts: [] };
    const { lines } = await page({ legalName: 'Kask OÜ', ...rest, address: { street: 'Pikk 1', street2: null, postalCode: '10123' } }, contracts.command('company.set-details'));
    expect(lines).toEqual([`${LEFT_EMPTY}Address · Address line 2, Address · City, Address · Region`]);
  });

  it.each([['en', 'Callback phone', LEFT_EMPTY], ['et', 'Tagasihelistamise telefon', 'Tühjaks jäetud. Praegune väärtus võib kustuda: ']] as const)('vendor.set-callback-phone with no phone (%s)', async (locale, phone, told) => {
    expect((await page({ vendorId: CUSTOMER, phone: null, expectedVersion: null }, contracts.command('vendor.set-callback-phone'), locale)).lines).toEqual([`${told}${phone}`]);
  });

  // RVA50: there is no value yet that could be cleared.
  const invoice = { commandId: '00000000-0000-4000-8000-0000000011c3', customerId: CUSTOMER, postingDate: '2026-12-22', draftId: null };
  it.each([
    ['en', 'sales.post-invoice', invoice, 'Document date, Supply date, Due date, Currency, Reference, Quote, Custom fields, Issued no., Draft, Draft version'],
    ['et', 'sales.post-invoice', invoice, 'Dokumendi kuupäev, Tarne kuupäev, Maksetähtaeg, Valuuta, Viide, Pakkumine, Lisaväljad, Väljastatud nr, Mustand, Mustandi versioon'],
    ['en', 'location.create', { code: 'TLN', name: 'Tallinn', bins: null }, 'Bins'],
    ['en', 'payment.record-made', { vendorId: CUSTOMER, postingDate: '2026-12-22', bankAccount: 'BANK', amount: 5 }, 'Currency, Payment reference, Applies to, Bank statement entry, Amount in account currency'],
  ] as const)('only the names, of a command that makes something new (%s, %s)', async (locale, command, value, empty) => {
    expect((await page(value, contracts.command(command), locale)).lines).toEqual([`${NOTHING_TO_CLEAR[locale]}${empty}`]);
  });

  it.each([
    ['customer.create', { customerId: CUSTOMER, name: 'Näide OÜ', countryCode: 'EE' }],
    ['vendor.create', { vendorId: CUSTOMER, name: 'Näide OÜ', countryCode: 'EE' }],
    ['company.create', { companyId: CUSTOMER, name: 'Näide OÜ', baseCurrency: 'EUR', country: 'EE', fiscalYearStart: '2026-01-01' }],
  ])('only the names, of a new record that names its country (%s)', async (command, value) => {
    const { lines } = await page(value, contracts.command(command));
    expect(lines).toEqual([expect.stringContaining(NOTHING_TO_CLEAR.en)]);
    expect(lines[0]).not.toContain(LEFT_EMPTY);
  });

  it.each([
    ['a draft', 'sales.post-invoice', { draftId: PERSON }],
    ['the version of a draft', 'sales.post-invoice', { draftVersion: 3 }],
    ['a quote', 'sales.post-invoice', { quoteId: PERSON }],
    ['an order', 'purchase.post-receipt', { orderNo: 'PO-1' }],
    ['the invoice it credits', 'sales.post-credit-memo', { invoiceNo: 'SI-1' }],
    ['an e-invoice', 'purchase.post-invoice', { inboundEInvoiceId: PERSON }],
    ['an id whose kind the contract does not say', 'payment.record-made', { bankEntryId: PERSON }],
    ['nothing, but takes the place of an earlier invitation', 'identity.invite-person', { email: 'mari@example.com' }],
    ['something that the contract does not know', 'sales.post-invoice', { mergeInto: 'SI-1' }],
  ])('and that a value may be cleared, when it names %s (%s)', async (_, command, value) => {
    expect((await page(value, contracts.command(command))).lines).toEqual([expect.stringContaining(LEFT_EMPTY)]);
  });

  it('a value may be cleared by a command that the catalogue does not know, and by one that names a record with a status', () => {
    expect(contracts.mayClear(contracts.command('sales.post-nothing'), {})).toBe(true);
    const worked = new Set(realCatalog.records!.filter(({ statusField }) => statusField).map(({ entity }) => entity));
    const naming = realCatalog.commands.flatMap(({ name, schema }) =>
      Object.entries(schema!.properties!).flatMap(([member, { 'x-reference': entity, 'x-new-id': isNew }]) => (entity && worked.has(entity) && !isNew ? [[name, member] as const] : [])),
    );
    expect(naming).toContainEqual(['sales.post-invoice', 'draftId']);
    expect(naming.filter(([name, member]) => !contracts.mayClear(contracts.command(name), { [member]: 'x' }))).toEqual([]);
  });

  it('a command makes something new by its name or by the id it draws, but not when it can clear a value, expects a version, or is a module\'s', () => {
    const makesNew = (name: string) => contracts.command(name).makesNew;
    for (const name of ['sales.post-invoice', 'journal.post', 'customer.create', 'sales.create-order', 'crm.log-interaction', 'payment.record-made']) expect([name, makesNew(name)]).toEqual([name, true]);
    for (const name of ['customer.update', 'company.set-details', 'sales.save-invoice-draft', 'vendor.record-bank-account-callback', 'posting.set-general-setup', 'follow-up.record', 'identity.invite-person']) expect([name, makesNew(name)]).toEqual([name, false]);

    const canClear = ({ properties = {} }: ContractSchema): boolean => Object.values(properties).some((member) => member['x-null-clears'] || canClear(member) || canClear(member.items ?? {}));
    const clearing = realCatalog.commands.filter(({ schema }) => canClear(schema!) || Object.hasOwn(schema!.properties!, 'expectedVersion')).map(({ name }) => name);
    expect(clearing).toContain('customer.update');
    expect(clearing.filter(makesNew)).toEqual([]);

    const partner = Contracts.of({ ...realCatalog, commands: realCatalog.commands.map((command) => ({ ...command, partner: true })) });
    expect(partner.command('sales.post-invoice').makesNew).toBe(false);
  });

  it('customer.update: what its contract says is cleared has a row, and what is left out of that keeps its value and is not named', async () => {
    const { rows, lines } = await page({ customerId: CUSTOMER, name: 'Kask OÜ', email: null, postingGroup: null, expectedVersion: 3 }, contracts.command('customer.update'));
    expect(rows).toMatchObject({ Name: 'Kask OÜ', 'E-mail': '(empty)' });
    expect(Object.keys(rows)).not.toContain('Phone');
    expect(lines).toEqual([`${LEFT_EMPTY}Posting group, VAT treatment, Blocked, Custom fields`]);
  });
});
