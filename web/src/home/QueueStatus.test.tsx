import { screen, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router';
import type { Company, QueueItem } from '../api/client';
import type { Locale } from '../contracts/types';
import type { Session } from '../shell/session';
import { HomePage } from '../shell/pages';
import { contractCatalog, fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';

// #920, from the review of the queue: a notice of work that ran by itself said "Snoozed". The status cell says what the server's
// QueueItemResponse.Status is: waiting, notice or snoozed; the words of a notice are T31 of docs/specs/approval-review-card.md.

const session: { value: Session | null } = { value: null };

vi.mock('../shell/session', () => ({ useSession: () => session.value }));
vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: null }) }));

const DEMO: Company = { id: 'demo', name: 'Demo OÜ', baseCurrency: 'EUR', timeZone: 'Europe/Tallinn' };

const item = (id: string, title: string, status: string) =>
  ({ id, title, command: 'customer.create', actor: { kind: 'person', name: 'Mari' }, createdAt: '2026-12-22T08:12:00Z', status }) as QueueItem;

function open(queue: QueueItem[], locale: Locale) {
  const client = fakeClient();
  client.listQueue.mockImplementation(async () => queue);
  session.value = {
    client,
    catalog: contractCatalog,
    views: [],
    companies: [DEMO],
    company: DEMO,
    switchCompany: () => {},
    commandLabel: (name) => name,
    permitted: () => true,
    operationPermitted: () => true,
  };
  return renderIn(
    <MemoryRouter initialEntries={['/']}>
      <Routes>
        <Route path="/" element={<HomePage />} />
      </Routes>
    </MemoryRouter>,
    locale,
  );
}

const statusOf = async (title: string) => {
  const row = (await screen.findByText(title)).closest('tr')!;
  const cells = within(row).getAllByRole('cell');
  return cells[cells.length - 1]!.textContent;
};

describe('the status of a queue item', () => {
  it.each([
    ['en', ['Waiting', 'Notice', 'Snoozed']],
    ['et', ['Ootel', 'Teade', 'Edasi lükatud']],
  ] as const)('says waiting, notice or snoozed (%s)', async (locale, [waiting, notice, snoozed]) => {
    open([item('a-1', 'An approval', 'waiting'), item('n-1', 'A notice', 'notice'), item('s-1', 'Snoozed work', 'snoozed')], locale);

    expect(await statusOf('An approval')).toBe(waiting);
    expect(await statusOf('A notice')).toBe(notice);
    expect(await statusOf('Snoozed work')).toBe(snoozed);
  });

  it('shows a status the app does not know as the server names it, never as another one', async () => {
    open([item('x-1', 'Something new', 'escalated')], 'en');

    expect(await statusOf('Something new')).toBe('escalated');
  });
});
