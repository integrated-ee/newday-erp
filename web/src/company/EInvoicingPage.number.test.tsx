import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen, waitFor } from '@testing-library/react';
import type { UserEvent } from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { Company } from '../api/client';
import type { AuthUser } from '../auth/auth';
import type { Locale, TypedError } from '../contracts/types';
import type { Session } from '../shell/session';
import { fakeClient, refused } from '../test/fixtures';
import { renderIn } from '../test/render';
import { EInvoicingPage } from './EInvoicingPage';

// Spec docs/specs/e-invoice-channel-seams.md 24i (#84): a request holds for one registration number, the one the person saw. The
// row's number is the company card's now, which can be newer than the session's.

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('../shell/session', () => ({ useSession: () => session.value }));

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));

const DEMO: Company = { id: 'demo', name: 'Demo OÜ', registrationNumber: '12345678', baseCurrency: 'EUR', timeZone: 'Europe/Tallinn' };

type Row = Record<string, unknown>;

const connection = (more: Row = {}): Row => ({ connected: false, sendOnly: false, pending: null, detail: null, confirmBy: null, error: null, ...more });

const status = (conn: Row | null, more: Row = {}): Row => ({
  id: 'toy',
  channel: 'toy',
  environment: 'test',
  connection: conn,
  confirmationMissing: false,
  reportsStatus: true,
  lastReceiveAt: null,
  lastReceiveError: null,
  registerSyncedAt: null,
  registerCount: null,
  registerError: null,
  ownCompanyListed: null,
  waitingCount: 0,
  waitingSince: null,
  waitingError: null,
  receives: true,
  registrationNumber: '87654321',
  ...more,
});

/** A client whose reads of the status answer these in turn (null for a company without a setup); the last repeats. */
function given(rows: (Row | null)[], permitted = true) {
  const answers = [...rows];
  const client = fakeClient();
  client.query.mockImplementation(async (name) => {
    if (name !== 'e-invoice.channel-status') return [];
    const row = answers.length > 1 ? answers.shift()! : answers[0]!;
    return row ? [row] : [];
  });
  auth.user = { id: 'p-1', name: 'Dev Admin', email: 'admin@dev', tenant: 'dev', scopes: ['setup.admin'], accessToken: 'dev:admin@dev' };
  session.value = {
    client,
    catalog,
    views: [],
    companies: [DEMO],
    company: DEMO,
    switchCompany: () => {},
    commandLabel: (name) => name,
    userScopes: ['setup.admin'],
    permitted: () => permitted,
    operationPermitted: () => permitted,
  };
  return client;
}

function open(locale: Locale = 'en') {
  return renderIn(
    <MemoryRouter initialEntries={['/setup/e-invoicing']}>
      <Routes>
        <Route path="/setup/e-invoicing" element={<EInvoicingPage />} />
      </Routes>
    </MemoryRouter>,
    locale,
  );
}

/** Presses the button; the command needs a reason, which the page asks for before or after that, and the last button of the name sends it. */
async function send(user: UserEvent, name: string, reason: string, reasonLabel = 'Reason') {
  if (!screen.queryByRole('textbox', { name: new RegExp(`^${reasonLabel}`) })) await user.click(await screen.findByRole('button', { name }));
  await user.type(await screen.findByRole('textbox', { name: new RegExp(`^${reasonLabel}`) }), reason);
  await user.click(screen.getAllByRole('button', { name }).at(-1)!);
}

/** What the open dialog says. */
const dialogText = async () => (await screen.findByRole('dialog')).textContent ?? '';

const OTHER = connection({ registrationNumber: '12345678', connectedForAnotherNumber: true });

describe('24i the company a request is for', () => {
  it.each([
    ['en', 'Company'],
    ['et', 'Ettevõte'],
  ] as const)('the status names the company with the number on its card (%s)', async (locale, label) => {
    given([status(connection())]);
    open(locale);

    expect(await screen.findByText(label)).toBeInTheDocument();
    expect(screen.getByText('Demo OÜ, 87654321')).toBeInTheDocument();
  });

  it('a company without a number is named without one', async () => {
    given([status(connection(), { registrationNumber: null })]);
    open();

    expect(await screen.findByText('Company')).toBeInTheDocument();
    expect(document.body.textContent).not.toMatch(/null|undefined|12345678/);
  });

  it.each([
    ['Connect', 'en', 'e-invoice.connect-channel', 'Reason', 'live'],
    ['Disconnect', 'en', 'e-invoice.disconnect-channel', 'Reason', 'live'],
    ['Ühenda operaatoriga', 'et', 'e-invoice.connect-channel', 'Põhjus', 'test'],
    ['Lõpeta ühendus', 'et', 'e-invoice.disconnect-channel', 'Põhjus', 'test'],
  ] as const)('the dialog of "%s" (%s) names the number and sends it', async (name, locale, command, reasonLabel, environment) => {
    const client = given([status(connection(), { environment })]);
    const { user } = open(locale);
    await user.click(await screen.findByRole('button', { name }));
    expect(await dialogText()).toContain('Demo OÜ, 87654321');

    await send(user, name, 'We start', reasonLabel);

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    const [sent, payload] = client.execute.mock.calls[0]!;
    expect(sent).toBe(command);
    expect(payload).toMatchObject({ registrationNumber: '87654321', environment });
  });

  it('after a refusal the dialog names the number the card has now, and the next request is for that one', async () => {
    const client = given([status(connection()), status(connection(), { registrationNumber: '11111111' })]);
    client.execute.mockResolvedValueOnce(refused({ code: 'e-invoice.registration-number-not-confirmed', message: 'Another number.', field: 'registrationNumber' } as TypedError));
    const { user } = open();
    await send(user, 'Connect', 'We start');
    await waitFor(async () => expect(await dialogText()).toContain('11111111'));
    expect(await dialogText()).toContain('Another number.');

    await user.click(screen.getAllByRole('button', { name: 'Connect' }).at(-1)!);

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(2));
    expect(client.execute.mock.calls.map(([, payload]) => payload.registrationNumber)).toEqual(['87654321', '11111111']);
  });
});

describe('24i a connection for another number', () => {
  it.each([
    ['en', 'Not connected', 'End that connection', 'Reason', 'Disconnect'],
    ['et', 'Ühendamata', 'Lõpeta see ühendus', 'Põhjus', 'Lõpeta ühendus'],
  ] as const)('is shown with its number and can be ended (%s)', async (locale, not, end, reasonLabel, confirm) => {
    const client = given([status(OTHER, { environment: 'live' })]);
    const { user } = open(locale);

    expect(await screen.findByText(not)).toBeInTheDocument();
    expect(document.body.textContent).toContain('12345678');
    await user.click(screen.getByRole('button', { name: end }));
    const text = await dialogText();
    expect(text).toContain('12345678');
    expect(text).not.toContain('87654321');
    await user.type(await screen.findByRole('textbox', { name: new RegExp(`^${reasonLabel}`) }), 'The number was wrong');
    await user.click(screen.getAllByRole('button', { name: confirm }).at(-1)!);

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    const [sent, payload] = client.execute.mock.calls[0]!;
    expect(sent).toBe('e-invoice.disconnect-channel');
    expect(payload).toMatchObject({ registrationNumber: '12345678', environment: 'live', provenance: { reason: 'The number was wrong' } });
  });

  it('does not keep the new number from being connected', async () => {
    const client = given([status(OTHER)]);
    const { user } = open();
    await screen.findByRole('button', { name: 'End that connection' });

    await send(user, 'Connect', 'We start');

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    expect(client.execute.mock.calls[0]![1]).toMatchObject({ registrationNumber: '87654321' });
  });

  it.each([
    ['there is none', connection({ connected: true, registrationNumber: '87654321' }), true],
    ['a request is pending', { ...OTHER, pending: 'connect' }, true],
    ['the person may not', OTHER, false],
  ])('cannot be ended when %s', async (_why, conn, permitted) => {
    given([status(conn)], permitted);
    open();

    await screen.findByText('Company');
    for (const button of screen.queryAllByRole('button', { name: 'End that connection' })) expect(button).toBeDisabled();
    if (!conn.pending) expect(screen.queryByRole('button', { name: 'End that connection' })).toBeNull();
  });
});

describe('24i what a request may do to an agreement that is there already', () => {
  it.each([
    ['en', 'Disconnect', /another program/i],
    ['et', 'Lõpeta ühendus', /teis\S* programm/i],
    ['en', 'Connect', /existing agreement/i],
    ['et', 'Ühenda operaatoriga', /olemasolev/i],
  ] as const)('the dialog says it (%s, %s)', async (locale, name, text) => {
    given([status(connection())]);
    const { user } = open(locale);
    await user.click(await screen.findByRole('button', { name }));

    expect(await dialogText()).toMatch(text);
  });
});
