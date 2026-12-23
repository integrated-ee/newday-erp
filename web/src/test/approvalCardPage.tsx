import { screen, waitFor, within } from '@testing-library/react';
import type { ReactNode } from 'react';
import { MemoryRouter, Route, Routes, useLocation } from 'react-router';
import type { Company } from '../api/client';
import { HttpApiClient } from '../api/http';
import { ApprovalPage } from '../approvals/pages';
import type { Locale } from '../contracts/types';
import { EventLabelsContext, ServerTextContext } from '../i18n/serverText';
import { cachedResolver, PrincipalProvider } from '../records/principals';
import { HomePage } from '../shell/pages';
import type { Session } from '../shell/session';
import { CommandInfoContext } from '../widgets/commandInfo';
import { holder } from './approvalCardHolder';
import { DEMO_ID, R1, type ApprovalCardServer } from './approvalCardServer';
import { renderIn } from './render';
import { realCatalog } from './vatReturnPages';

/*
 * Shared setup of the approval card's tests (docs/specs/approval-review-card.md, #116): the queue and the card on the real
 * HttpApiClient over `ApprovalCardServer`. Each test file mocks `../shell/session` and `../auth/AuthProvider` with the
 * holder in `approvalCardHolder` (vi.mock is per file).
 */

export const COMPANY: Company = { id: DEMO_ID, name: 'Demo OÜ', registrationNumber: '12345678', baseCurrency: 'EUR', timeZone: 'Europe/Tallinn' };
export const SECOND: Company = { id: '0d000000-0000-4000-8000-000000000002', name: 'Second AS', baseCurrency: 'EUR', timeZone: 'Europe/Tallinn' };

export function clientOf(server: ApprovalCardServer): HttpApiClient {
  const client = new HttpApiClient({ baseUrl: '', getToken: async () => 'token', fetch: server.fetch });
  // The contracts are read once for the whole file; the client needs them to send a command.
  client.getContracts = async () => realCatalog;
  return client;
}

export interface Options {
  locale?: Locale;
  company?: Company;
  /** Commands `GET /me/commands` does not name for this person. */
  notPermitted?: readonly string[];
  at?: string;
}

export function sessionOf(server: ApprovalCardServer, { company = COMPANY, notPermitted = [], locale = 'en' }: Options = {}): Session {
  return {
    client: clientOf(server),
    catalog: realCatalog,
    views: [],
    companies: [COMPANY, SECOND],
    company,
    switchCompany: () => {},
    commandLabel: (name) => realCatalog.commands.find((c) => c.name === name)?.label[locale] ?? name,
    userScopes: ['approval.decide'],
    permitted: (name) => !notPermitted.includes(name),
    operationPermitted: () => true,
  };
}

function LocationProbe() {
  const { pathname, search } = useLocation();
  return <output data-testid="location">{pathname + search}</output>;
}

export const cardPath = (id: string = R1) => `/approvals/${id}`;

function Providers({ children }: { children: ReactNode }) {
  const { client, company, commandLabel, permitted } = holder.session;
  return (
    <ServerTextContext.Provider value={realCatalog.messages ?? null}>
      <EventLabelsContext.Provider value={realCatalog.events ?? []}>
        <CommandInfoContext.Provider value={{ label: commandLabel, isAvailable: (name: string) => permitted?.(name) ?? true }}>
          <PrincipalProvider resolve={cachedResolver((id) => client.getPrincipal(id, company.id))}>{children}</PrincipalProvider>
        </CommandInfoContext.Provider>
      </EventLabelsContext.Provider>
    </ServerTextContext.Provider>
  );
}

/** Made anew on every render: the session is mocked, not a context, so React would keep an element it knows. */
const pages = () => (
  <>
    <Routes>
      <Route path="/" element={<HomePage />} />
      <Route path="/approvals/:approvalId" element={<ApprovalPage />} />
      <Route path="/records/:entity/:id" element={<p>Record page</p>} />
    </Routes>
    <LocationProbe />
  </>
);

/** Opens an address (R1's card, unless told otherwise). */
export function open(server: ApprovalCardServer, options: Options = {}) {
  holder.session = sessionOf(server, options);
  const tree = () => (
    <Providers>
      <MemoryRouter initialEntries={[options.at ?? cardPath()]}>{pages()}</MemoryRouter>
    </Providers>
  );
  const utils = renderIn(tree(), options.locale ?? 'en');
  return {
    ...utils,
    /** The person switches company; the page stays open. */
    switchTo: (company: Company) => {
      holder.session = sessionOf(server, { ...options, company });
      utils.rerender(tree());
    },
  };
}

/** The texts of the spec, "Texts", as the tests read them. */
export const T = {
  1: 'Waiting for approval',
  4: "A change like this needs a person's approval when it does not come from a person.",
  6: 'Written by the one who asked. The system has not checked it.',
  7: 'No reason was given.',
  10: 'Nothing is posted to the ledger.',
  11: 'Added automatically',
  12: 'Document numbers may differ: they are given when you approve.',
  15: 'You do not have permission to see the content of this command.',
  16: 'Open the request it approves',
  17: 'Working out what happens…',
  18: 'What happens could not be worked out, so you cannot approve yet.',
  19: 'There is no such request in this company.',
  20: "This is your own request, or your agent's. Another person has to approve it, and sees here what happens.",
  21: 'You can reject the request, but not approve it.',
  22: 'You can read this request but not answer it. Ask an administrator of this company for permission to approve.',
  23: 'Sign out, sign in again and open the request within 15 minutes.',
  25: 'Approving…',
  26: 'What happens has changed since you looked. Nothing was approved. Check it and approve again.',
  27: 'This request cannot be carried out now.',
  28: 'Anne Aas has approved this request.',
  30: 'Back to the queue',
  31: 'Notice',
  32: 'No answer came. Checking what happened…',
  33: 'The request still waits: your approval has not gone through yet. You can approve again; it is never carried out twice.',
  34: 'There is no connection, so we do not know yet whether your answer went through.',
  35: 'Why do you reject it?',
  36: 'Choose a reason.',
  39: 'The request still waits: your answer has not gone through yet. You can send it again.',
  40: '(empty)',
} as const;

export const APPROVED = 'Approved: Post sales invoice.';
export const REJECTED = 'Rejected: Post sales invoice. Nothing was changed.';

export const H = { why: 'Why a person is needed', reason: 'Reason and sources', asked: 'What was asked', effect: 'What happens if you approve' } as const;

/** A part of the card: the region its level-2 heading names. */
export const part = (name: string) => screen.getByRole('region', { name });
export const button = (name: string | RegExp) => screen.getByRole('button', { name });
export const noButton = (name: string | RegExp) => expect(screen.queryByRole('button', { name })).toBeNull();
export const pageText = () => (document.body.textContent ?? '').replace(/\s+/g, ' ');
export const location = () => screen.getByTestId('location').textContent;

/** Waits until *Approve* can be pressed: the effect is shown. */
export async function ready() {
  await waitFor(() => expect(button('Approve')).toBeEnabled());
  return button('Approve');
}

/** The cells of the rows under T26. */
export function changedRows(): string[][] {
  const table = screen.getAllByRole('table').find((t) => within(t).queryAllByRole('columnheader').map((h) => h.textContent).join() === 'Field,Before,Now');
  if (!table) throw new Error('No table Field, Before, Now.');
  return within(table)
    .getAllByRole('row')
    .slice(1)
    .map((row) => [...row.querySelectorAll('th, td')].map((cell) => cell.textContent ?? ''));
}

/** True when `first` stands before `second` on the page. */
export const before = (first: Element, second: Element) => (first.compareDocumentPosition(second) & Node.DOCUMENT_POSITION_FOLLOWING) !== 0;
