import { within } from '@testing-library/react';
import { H, open, part, ready } from '../test/approvalCardPage';
import { ApprovalCardServer, DEMO_ID, effectStep, LABELS, r1, stored } from '../test/approvalCardServer';

/*
 * Spec docs/specs/approval-review-card.md, erratum RVA36 (#116), written with the implementation: a step says when nobody
 * asked for it (T11), and when somebody asked for it in another request that this one approves (T57).
 */

vi.mock('../shell/session', async () => {
  const { holder } = await import('../test/approvalCardHolder');
  return { useSession: () => holder.session };
});
vi.mock('../auth/AuthProvider', async () => {
  const { holder } = await import('../test/approvalCardHolder');
  return { useAuth: () => ({ user: holder.user, service: { kind: 'dev' }, loading: false, signOut: async () => {}, signInAgain: async () => {} }) };
});

const id = (last: number) => `cccccccc-0000-4000-8000-00000000000${last}`;
const inner = (last: number) => `aaaaaaaa-0000-4000-8000-00000000000${last}`;
const customer = (label: string) => effectStep({ command: 'customer.create', commandId: id(1), events: [{ stream: 'customer/1', type: label, data: {} }] });
const step = (command: string, commandId?: string) => effectStep({ command, ...(commandId ? { commandId } : {}) });
const approves = (request: string, commandId?: string) => ({
  ...step('approval.approve', commandId),
  events: [{ stream: `approval/${DEMO_ID}:${request}`, type: 'approval.approved', data: { approvalId: request } }],
});

/** The heading of each step in the effect, with what the card says of where it comes from. */
const steps = (effect: HTMLElement) =>
  within(effect)
    .getAllByRole('heading', { level: 3 })
    .map((heading) => {
      const said = heading.parentElement!.textContent!;
      const mark = ['Added automatically', 'Lisandub automaatselt', 'Comes from another request that this one approves', 'Tuleb teisest taotlusest, mille see taotlus kinnitab'].find((text) => said.includes(text));
      return [heading.querySelector('bdi')!.textContent, mark ?? null];
    });

describe.each([
  ['en', 'Added automatically', 'Comes from another request that this one approves'],
  ['et', 'Lisandub automaatselt', 'Tuleb teisest taotlusest, mille see taotlus kinnitab'],
] as const)('RVA36 (%s)', (locale, added, fromOther) => {
  const open3 = async (run: ReturnType<typeof effectStep>[]) => {
    const server = new ApprovalCardServer(
      r1({
        steps: [
          stored('customer.create', LABELS.createCustomer, { name: 'Kask OÜ' }, id(1)),
          stored('approval.approve', LABELS.approve, { approvalId: inner(8) }, id(2)),
          stored('customer.update', LABELS.updateCustomer, { name: 'Kask AS' }, id(3)),
        ],
      }),
    );
    server.effect = () => run;
    open(server, { locale });
    if (locale === 'en') await ready();
  };
  const effect = () => (locale === 'en' ? part(H.effect) : part('Mis juhtub, kui kinnitad'));

  it('marks what a reactor adds, and what runs because another request is approved', async () => {
    await open3([
      customer('customer.created'),
      step('sales.post-invoice'), // added by a reactor
      approves(inner(8), id(2)),
      step('item.create'), // the other request's
      step('sales.post-invoice'), // what its command adds
      approves(inner(9)), // it approves one more
      step('item.update'),
      step('customer.update', id(3)),
      step('sales.post-invoice'), // added by a reactor again
    ]);
    await vi.waitFor(() => expect(within(effect()).getAllByRole('heading', { level: 3 })).toHaveLength(9));

    expect(steps(effect()).map(([, mark]) => mark)).toEqual([null, added, null, fromOther, fromOther, fromOther, fromOther, null, added]);
  });
});
