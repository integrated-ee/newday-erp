import { screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router';
import { ExactNumber } from '../api/exactJson';
import type { ContractSchema, Locale, RecordData } from '../contracts/types';
import { cachedResolver, PrincipalProvider } from '../records/principals';
import { COMPANY, SECOND } from '../test/approvalCardPage';
import { renderIn } from '../test/render';
import { realCatalog } from '../test/vatReturnPages';
import { Contracts, type Contract } from './labels';
import { CardContext, Fields, membersOf } from './values';

/*
 * Spec docs/specs/approval-review-card.md, decisions 6 to 8 (#116), written with the implementation: a value of a stored
 * command is read by its contract, and never says more or less than the server wrote.
 */

const contracts = Contracts.of(realCatalog);
const PERSON = '00000000-0000-4000-8000-0000000000aa';
const CUSTOMER = '00000000-0000-4000-8000-0000000011c1';
const described = (properties: Record<string, ContractSchema>, contract: Partial<Contract> = {}): Contract => ({ schema: { properties }, own: true, module: 'sales', nullKeeps: true, ...contract });

/** Shows a stored object by its contract, and answers each label with what stands beside it. */
async function shown(value: Record<string, unknown>, contract: Contract, locale: Locale = 'en'): Promise<Record<string, string>> {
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
          <Fields members={membersOf(value, contract.schema, contract, contracts)} />
        </CardContext.Provider>
      </PrincipalProvider>
    </MemoryRouter>,
    locale,
  );
  await vi.waitFor(() => expect(container).not.toHaveTextContent('…'));
  const rows = Object.fromEntries([...container.querySelectorAll('.record-field')].map((row) => [row.querySelector('dt')!.textContent!, row.querySelector('dd')!.textContent!.replaceAll(' ', ' ')]));
  unmount();
  return rows;
}

const said = (en: string, more: ContractSchema = {}): ContractSchema => ({ 'x-labels': { en }, ...more });

it('numbers: money with two decimals or all it has, a quantity as short as it is, and nothing rounded', async () => {
  const contract = described({
    fee: said('Fee', { type: 'number', 'x-money': true }),
    cost: said('Unit cost', { type: 'number', 'x-money': true, 'x-scale': 6 }),
    quantity: said('Quantity', { type: 'number', 'x-scale': 5 }),
    year: said('Year', { type: 'integer' }),
  });
  const value = { fee: 1200, cost: new ExactNumber('0.123456'), quantity: new ExactNumber('2.50000'), year: 2026, extra: new ExactNumber('1200.00'), huge: new ExactNumber('1.2e30') };
  expect(await shown(value, contract)).toEqual({ Fee: '1,200.00', 'Unit cost': '0.123456', Quantity: '2.5', Year: '2026', extra: '1,200.00', huge: '1.2e30' });
  // A label in English only is the Estonian one of a like-named field, when there is one (RVA27).
  expect(await shown({ fee: 1200, quantity: new ExactNumber('2.50000') }, contract, 'et')).toEqual({ Fee: '1 200,00', Kogus: '2,5' });
});

it('a date is written as in the reader\'s language and kept on one line; what is no date is shown as a text', async () => {
  const contract = described({ due: said('Due', { format: 'date' }), at: said('At', { format: 'date-time' }), odd: said('Odd', { format: 'date' }) });
  const value = { due: '2026-11-19', at: '2026-11-19T22:30:00Z', odd: '‮2026-11-19' };
  expect(await shown(value, contract)).toEqual({ Due: '2026-11-19', At: '2026-11-20 00:30', Odd: '[U+202E]2026-11-19' });
  expect(await shown(value, contract, 'et')).toEqual({ Due: '19.11.2026', At: '20.11.2026 00:30', Odd: '[U+202E]2026-11-19' });
});

it('the members stand in the order of the contract, and one that it does not know is shown last', async () => {
  const contract = described({ first: said('First'), second: said('Second') });
  expect(Object.keys(await shown({ stray: 'x', second: 'b', first: 'a' }, contract))).toEqual(['First', 'Second', 'stray']);
});

describe('a null', () => {
  const properties = { kept: said('Kept'), cleared: said('Cleared', { 'x-null-clears': true }) };
  const nothing = { kept: null, cleared: null, stray: null };

  it('that changes nothing is left out of a command of the product, and every other one is said', async () => {
    expect(await shown(nothing, described(properties))).toEqual({ Cleared: '(empty)', stray: '(empty)' });
  });

  it('of anything else is always said: only the product\'s contracts tell what a null does', async () => {
    expect(await shown(nothing, described(properties, { own: false, nullKeeps: false }))).toEqual({ Kept: '(empty)', Cleared: '(empty)', stray: '(empty)' });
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
  const { container } = renderIn(
    <MemoryRouter>
      <CardContext.Provider value={{ catalog: realCatalog, contracts, records: [], company: COMPANY, companies: [COMPANY], readRecord: async () => null, commandLabel: (name) => contracts.commandLabel(name, 'en') }}>
        <Fields members={membersOf({ steps }, contracts.command('schedule.create').schema, contracts.command('schedule.create'), contracts)} />
      </CardContext.Provider>
    </MemoryRouter>,
  );
  expect(screen.getByText('Change customer')).toBeInTheDocument();
  const rows = [...container.querySelectorAll('td .record-field')].map((row) => row.textContent);
  // As for the command itself: its VAT number is cleared, and a name that cannot be cleared is not said.
  expect(rows).toEqual(['Payment terms (days)0', 'VAT number(empty)']);
});
