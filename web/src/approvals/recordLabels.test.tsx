import { screen, waitFor } from '@testing-library/react';
import { adaptCatalog } from '../api/adapt';
import type { Locale } from '../contracts/types';
import { button, changedRows, COMPANY, H, open, part } from '../test/approvalCardPage';
import { ApprovalCardServer, effectStep, INVOICE_COMMAND } from '../test/approvalCardServer';
import type { EffectStep } from './compareEffects';
import { Contracts } from './labels';

/*
 * Spec docs/specs/explain-palette-et.md, decision 7c and E42 (#1027), written with the implementation: the approval page names a
 * record that is no kind of its own by the label of its state type, over the contracts as generated.
 */

vi.mock('../shell/session', async () => {
  const { holder } = await import('../test/approvalCardHolder');
  return { useSession: () => holder.session };
});
vi.mock('../auth/AuthProvider', async () => {
  const { holder } = await import('../test/approvalCardHolder');
  return { useAuth: () => ({ user: holder.user, service: { kind: 'dev' }, loading: false, signOut: async () => {}, signInAgain: async () => {} }) };
});

const saves = (record: string, data: unknown = {}): EffectStep => effectStep({ command: 'company.set-details', commandId: INVOICE_COMMAND, records: [{ record, version: 2, data }] });

const RECORDS = [
  ['finance.company-details', 'Company details', 'Ettevõtte andmed'],
  ['documents.company-logo', 'Company logo', 'Ettevõtte logo'],
  ['company-archive', 'Company archive status', 'Ettevõtte arhiivi olek'],
] as const;

describe.each(['en', 'et'] as const)('E42 (%s): the effect names a record that is no kind of its own', (locale: Locale) => {
  const press = locale === 'en' ? 'Approve' : 'Kinnita';

  it.each(RECORDS)('%s', async (category, english, estonian) => {
    const server = new ApprovalCardServer();
    server.effect = () => [saves(`${category}/${COMPANY.id}`)];
    open(server, { locale });
    await waitFor(() => expect(button(press)).toBeEnabled());

    const effect = part(locale === 'en' ? H.effect : 'Mis juhtub, kui kinnitad');
    expect(effect).toHaveTextContent(`${locale === 'en' ? english : estonian} ${COMPANY.name}`);
    expect(effect).not.toHaveTextContent(category);
  });
});

it('E42: the table of what changed since names it too', async () => {
  const server = new ApprovalCardServer();
  let name = 'Kask OÜ';
  server.effect = () => [saves(`finance.company-details/${COMPANY.id}`, { legalName: name })];
  const { user } = open(server);
  await waitFor(() => expect(button('Approve')).toBeEnabled());
  // The record is another one now: the row is the record's own.
  server.effect = () => [saves(`documents.company-logo/${COMPANY.id}`, { legalName: name })];
  name = 'Tamm OÜ';
  await user.click(button('Approve'));
  await screen.findByText(/What happens has changed/);

  expect(JSON.stringify(changedRows())).toContain('Company details');
  expect(JSON.stringify(changedRows())).toContain('Company logo');
  expect(JSON.stringify(changedRows())).not.toContain('company-');
});

describe('what a record is called', () => {
  const contracts = Contracts.of(
    adaptCatalog({
      commands: [],
      records: [{ entity: 'customer', stream: 'sales.customer', label: { en: 'Customer', et: 'Klient' }, titleField: 'name', fields: [] }],
      messages: { records: { 'ledger.setup': { en: 'Ledger setup', et: 'Pearaamatu seadistus' }, 'only.english': { en: 'Only English' } } },
    }),
  );

  it.each([
    ['a kind of record', 'sales.customer/x', 'Customer', 'Klient'],
    ['no kind of its own', 'ledger.setup/x', 'Ledger setup', 'Pearaamatu seadistus'],
    ['one whose key is withheld', 'ledger.setup', 'Ledger setup', 'Pearaamatu seadistus'],
    ['one without an Estonian label', 'only.english/x', 'Only English', 'Only English'],
    ['one that the server does not name', 'gone.box/x', 'gone.box', 'gone.box'],
  ])('%s', (_, key, english, estonian) => {
    expect(contracts.recordLabel(key, 'en')).toBe(english);
    expect(contracts.recordLabel(key, 'et')).toBe(estonian);
  });

  it('on an older server, that names no such record, is its category', () => {
    expect(Contracts.of(adaptCatalog({ commands: [], messages: { errors: {} } })).recordLabel('ledger.setup/x', 'en')).toBe('ledger.setup');
  });
});
