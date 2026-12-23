import { waitFor, within } from '@testing-library/react';
import { H, open, part, ready } from '../test/approvalCardPage';
import { ApprovalCardServer, CUSTOMER_ID, r1 } from '../test/approvalCardServer';

/*
 * Spec docs/specs/approval-review-card.md, RVA49 and the links of RV84 (#116), written with the implementation: what the
 * asker names as the sources of a request.
 */

vi.mock('../shell/session', async () => {
  const { holder } = await import('../test/approvalCardHolder');
  return { useSession: () => holder.session };
});
vi.mock('../auth/AuthProvider', async () => {
  const { holder } = await import('../test/approvalCardHolder');
  return { useAuth: () => ({ user: holder.user, service: { kind: 'dev' }, loading: false, signOut: async () => {}, signInAgain: async () => {} }) };
});

const GONE = '00000000-0000-4000-8000-0000000011c2';

/** Each source as it is read, with the address its link opens. */
const sources = () => within(part(H.reason)).getAllByRole('listitem').map((item) => [item.textContent, within(item).queryByRole('link')?.getAttribute('href') ?? null]);

it.each([
  ['the name says it already', 'Põhja Kohvik', 'Customer: Põhja Kohvik OÜ'],
  ['the name says it already, but for capitals and blanks', ' põhja kohvik oü ', 'Customer: Põhja Kohvik OÜ'],
  ['nothing', null, 'Customer: Põhja Kohvik OÜ'],
  ['something else', 'Contract of 1 December', 'Customer: Põhja Kohvik OÜ · Contract of 1 December'],
  ['something longer', 'Põhja Kohvik OÜ, by phone ‮', 'Customer: Põhja Kohvik OÜ · Põhja Kohvik OÜ, by phone [U+202E]'],
])('RVA49: a record is named by its own name with a link to it, and by what the asker calls it when that is %s', async (_, label, shown) => {
  const server = new ApprovalCardServer(r1({ sources: [{ kind: 'customer', id: CUSTOMER_ID, label }] }));
  open(server);
  await ready();
  await waitFor(() => expect(sources()).toEqual([[shown, `/records/customer/${CUSTOMER_ID}`]]));
});

it('RV84, RVA49: a record that cannot be read, and what is no record, are text', async () => {
  const named = [
    { kind: 'customer', id: GONE, label: 'Põhja Kohvik' },
    { kind: 'customer', id: GONE, label: null },
    { kind: 'customer', id: '../../users/1?x=y', label: ' ' },
    { kind: 'file', id: 'f-1', label: 'timesheet.pdf' },
    { kind: 'https://example.com', id: 'T-7', label: null },
  ];
  const server = new ApprovalCardServer(r1({ sources: named }));
  open(server);
  await ready();
  await waitFor(() =>
    expect(sources()).toEqual([
      ['Customer: Põhja Kohvik', null],
      [`Customer: ${GONE}`, null],
      ['Customer: ../../users/1?x=y', null],
      ['file: timesheet.pdf', null],
      ['https://example.com: T-7', null],
    ]),
  );
  // Only records are looked for, each once, and an id cannot lead to another address.
  const read = server.sent.map(({ path }) => path).filter((path) => path.startsWith('/records') || path.includes('users'));
  expect(read.filter((path) => path !== `/records/customer/${CUSTOMER_ID}`).sort()).toEqual([`/records/customer/${encodeURIComponent('../../users/1?x=y')}`, `/records/customer/${GONE}`]);
});
