import { screen, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router';
import { adaptCatalog } from '../api/adapt';
import type { Approval } from '../api/approvals';
import type { Locale } from '../contracts/types';
import { effectStep, r1, stored } from '../test/approvalCardServer';
import { COMPANY, part } from '../test/approvalCardPage';
import { renderIn } from '../test/render';
import { EffectView } from './Effect';
import { Contracts } from './labels';
import { Asked } from './RequestParts';
import { CardContext } from './values';

/*
 * Spec docs/specs/approval-review-card.md, RVA9 and T56 (#116), written with the implementation: a partner module names its
 * command and its fields itself, so the card says whose words they are, with the contract name that the module cannot choose.
 */

const field = (en: string) => ({ type: 'string', 'x-labels': { en } });
const catalog = adaptCatalog({
  commands: [
    { name: 'acme.pack', module: 'acme', partner: true, labels: { en: 'Pack box', et: 'Paki kast' }, fields: [], schema: { properties: { commandId: { type: 'string' }, boxNo: field('Box no.') } } },
    { name: 'customer.create', module: 'sales', labels: { en: 'Create customer', et: 'Loo klient' }, fields: [], schema: { properties: { commandId: { type: 'string' }, name: field('Name') } } },
  ],
  events: [
    { name: 'acme.box-packed', module: 'acme', partner: true, labels: { en: 'Box packed' }, schema: { properties: { boxNo: field('Box no.') } } },
    { name: 'customer.created', module: 'sales', labels: { en: 'Customer created' }, schema: { properties: { name: field('Name') } } },
  ],
});

const contracts = Contracts.of(catalog);

const packing = stored('acme.pack', { en: 'Pack box', et: 'Paki kast' }, { boxNo: 'B-7' });
const creating = stored('customer.create', { en: 'Create customer', et: 'Loo klient' }, { name: 'Uus Klient' });
const request = { ...r1({ steps: [{ ...packing, partnerModule: 'acme' }, creating] as never }), own: false } as unknown as Approval;
const ran = [packing, creating].map(({ command, commandId }, i) =>
  effectStep({
    command,
    commandId,
    events: i === 0 ? [{ stream: 'acme.box/x:B-7', type: 'acme.box-packed', data: { boxNo: 'B-7' } }] : [{ stream: 'sales.customer/x:1', type: 'customer.created', data: { name: 'Uus Klient' } }],
  }),
);

function show(locale: Locale = 'en') {
  renderIn(
    <MemoryRouter>
      <CardContext.Provider value={{ catalog, contracts, records: [], company: COMPANY, companies: [COMPANY], readRecord: async () => null, commandLabel: (name) => contracts.commandLabel(name, locale) }}>
        <Asked request={request} />
        <section aria-label="effect">
          <EffectView effect={{ steps: ran, warnings: [], at: '2026-12-22T08:12:00Z' }} request={request} commandId="card" />
        </section>
      </CardContext.Provider>
    </MemoryRouter>,
    locale,
  );
}

const T56 = 'This comes from the module “acme”. Its name and the names of its fields are the module\'s own.';

it('is told once under the command that was asked, and once under the step that runs it', () => {
  show();
  for (const [where, name] of [[part('What was asked'), 'acme.pack'], [part('effect'), 'acme.pack']] as const) {
    const told = within(where).getAllByText((_, element) => element?.tagName === 'P' && element.textContent === `${name} ${T56}`);
    expect(told).toHaveLength(1);
  }
});

it('stands with the module\'s command, not with the product\'s', () => {
  show();
  const [first, second] = within(part('What was asked')).getAllByRole('listitem');
  expect(first).toHaveTextContent('Pack box');
  expect(first).toHaveTextContent(T56);
  expect(first).toHaveTextContent('Box no.B-7');
  expect(second).toHaveTextContent('Create customer');
  expect(second).not.toHaveTextContent('module');
});

it('is in Estonian too', () => {
  show('et');
  expect(screen.getAllByText((_, element) => element?.tagName === 'P' && element.textContent === 'acme.pack See tuleb moodulist „acme”. Nimetus ja väljade nimed on mooduli enda antud.')).toHaveLength(2);
});
