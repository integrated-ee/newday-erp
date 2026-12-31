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
import { fakeClient, refused, UUID } from '../test/fixtures';
import { renderIn } from '../test/render';
import { EInvoicingPage } from './EInvoicingPage';

// Spec docs/specs/e-invoice-channel-seams.md ES94 and decision 24 (#84): the page /setup/e-invoicing. It reads the one row
// of `e-invoice.channel-status`. The messages set aside come with the mailbox.

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('../shell/session', () => ({ useSession: () => session.value }));

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));

const DEMO: Company = { id: 'demo', name: 'Demo OÜ', registrationNumber: '12345678', baseCurrency: 'EUR', timeZone: 'Europe/Tallinn' };

const CONNECT = { en: 'Connect', et: 'Ühenda operaatoriga' } as const;
const DISCONNECT = { en: 'Disconnect', et: 'Lõpeta ühendus' } as const;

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

const asked = (client: ReturnType<typeof fakeClient>) => client.query.mock.calls.filter(([name]) => name === 'e-invoice.channel-status').length;
const bodyText = () => document.body.textContent ?? '';

/** Presses the button; the command needs a reason, which the page asks for before or after that, and the last button of the name sends it. */
async function send(user: UserEvent, name: string, reason: string, reasonLabel = 'Reason') {
  if (!screen.queryByRole('textbox', { name: new RegExp(`^${reasonLabel}`) })) await user.click(await screen.findByRole('button', { name }));
  await user.type(await screen.findByRole('textbox', { name: new RegExp(`^${reasonLabel}`) }), reason);
  await user.click(screen.getAllByRole('button', { name }).at(-1)!);
}

describe('ES94 the state of the channel', () => {
  it.each(['en', 'et'] as const)('a company that is not connected can be connected and disconnected (%s)', async (locale) => {
    // Decision 24: an agreement may exist from before New Day, so Disconnect is there as well.
    given([status(connection())]);
    open(locale);

    expect(await screen.findByRole('button', { name: CONNECT[locale] })).toBeEnabled();
    expect(screen.getByRole('button', { name: DISCONNECT[locale] })).toBeEnabled();
    expect(screen.getByText(locale === 'en' ? 'Not connected' : 'Ühendamata')).toBeInTheDocument();
  });

  it('a connected company shows what is left to do, and until when, as plain text', async () => {
    given([status(connection({ connected: true, sendOnly: true, detail: 'Confirm it <a href="https://operator.example">here</a>', confirmBy: '2026-11-12T10:00:00Z' }))]);
    open();

    expect(await screen.findByText('Connected')).toBeInTheDocument();
    expect(bodyText()).toContain('Confirm it <a href="https://operator.example">here</a>');
    expect(document.querySelector('a[href*="operator.example"]')).toBeNull();
    expect(bodyText()).toContain('2026-11-12');
    expect(screen.queryByText('Not connected')).toBeNull();
  });

  it.each(['connect', 'disconnect'])('while a %s has no answer nothing more can be asked', async (pending) => {
    given([status(connection({ pending }))]);
    open();

    expect(await screen.findByText(/waiting for the operator/i)).toBeInTheDocument();
    for (const button of screen.queryAllByRole('button', { name: /^(Connect|Disconnect)$/ })) expect(button).toBeDisabled();
  });

  it('shows why the last request failed, and connecting can be tried again', async () => {
    given([status(connection({ error: 'Another operator is active' }))]);
    open();

    expect(await screen.findByText(/Another operator is active/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Connect' })).toBeEnabled();
  });

  it('says how many documents wait, since when and why', async () => {
    given([status(connection({ connected: true }), { waitingCount: 7, waitingSince: '2026-11-05T09:00:00Z', waitingError: 'connection refused' })]);
    open();

    await screen.findByText('Connected');
    expect(bodyText()).toMatch(/(?<!\d)7(?!\d)/);
    expect(bodyText()).toContain('2026-11-05');
    expect(bodyText()).toContain('connection refused');
  });

  it.each([true, false])('warns when the company is missing from the receiver list after the last day (%s)', async (confirmationMissing) => {
    given([status(connection({ connected: true, detail: 'Confirm it', confirmBy: '2026-11-12T10:00:00Z' }), { confirmationMissing, ownCompanyListed: false })]);
    open();

    await screen.findByText('Connected');
    expect(screen.queryAllByRole('alert')).toHaveLength(confirmationMissing ? 1 : 0);
  });

  it('a channel that needs no connection offers none', async () => {
    given([status(null, { channel: 'plain-channel' })]);
    open();

    expect(await screen.findByText(/plain-channel/)).toBeInTheDocument();
    expect(screen.queryAllByRole('button', { name: /connect/i })).toEqual([]);
  });

  it('a company without a setup is told so', async () => {
    given([null]);
    open();

    expect(await screen.findByText(/not set up/i)).toBeInTheDocument();
    expect(screen.queryAllByRole('button', { name: /connect/i })).toEqual([]);
  });

  it('a read that fails says so and does not say that nothing is set up', async () => {
    const client = given([null]);
    client.query.mockRejectedValue(new Error('The network did not answer.'));
    open();

    expect(await screen.findByRole('alert')).toBeInTheDocument();
    expect(screen.queryByText(/not set up/i)).toBeNull();
  });

  it('a person who may not connect sees the state without the buttons', async () => {
    given([status(connection({ connected: true }))], false);
    open();

    expect(await screen.findByText('Connected')).toBeInTheDocument();
    expect(screen.queryAllByRole('button', { name: /connect/i })).toEqual([]);
  });
});

describe('ES94 Connect and Disconnect', () => {
  it.each([
    ['e-invoice.connect-channel', CONNECT, 'connect', 'en', 'Reason'],
    ['e-invoice.connect-channel', CONNECT, 'connect', 'et', 'Põhjus'],
    ['e-invoice.disconnect-channel', DISCONNECT, 'disconnect', 'en', 'Reason'],
    ['e-invoice.disconnect-channel', DISCONNECT, 'disconnect', 'et', 'Põhjus'],
  ] as const)('%s goes out once with the reason, and the page reads the state again (%#)', async (command, name, pending, locale, reasonLabel) => {
    const client = given([status(connection()), status(connection({ pending }))]);
    const { user } = open(locale);
    await screen.findByRole('button', { name: name[locale] });
    const before = asked(client);

    await send(user, name[locale], 'We start with e-invoices', reasonLabel);

    await waitFor(() => expect(asked(client)).toBeGreaterThan(before));
    expect(client.execute).toHaveBeenCalledTimes(1);
    const [sent, payload, company] = client.execute.mock.calls[0]!;
    expect([sent, company]).toEqual([command, 'demo']);
    expect(payload.commandId).toMatch(UUID);
    expect(payload.provenance).toEqual({ reason: 'We start with e-invoices' });
  });

  it('nothing goes out without a reason', async () => {
    const client = given([status(connection())]);
    const { user } = open();
    await user.click(await screen.findByRole('button', { name: 'Connect' }));

    await screen.findByRole('textbox', { name: /^Reason/ });
    const button = screen.getAllByRole('button', { name: 'Connect' }).at(-1)!;
    if (!button.hasAttribute('disabled')) await user.click(button);

    expect(client.execute).not.toHaveBeenCalled();
  });

  it.each([true, false])('"Send only" is what the person chose (%s)', async (sendOnly) => {
    const client = given([status(connection())]);
    const { user } = open();
    if (!screen.queryByRole('checkbox', { name: 'Send only' })) await user.click(await screen.findByRole('button', { name: 'Connect' }));
    const box = await screen.findByRole<HTMLInputElement>('checkbox', { name: 'Send only' });
    if (box.checked !== sendOnly) await user.click(box);

    await send(user, 'Connect', 'We start');

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    expect(client.execute.mock.calls[0]![1]).toMatchObject({ sendOnly });
  });

  it('a refusal is shown', async () => {
    const client = given([status(connection())]);
    client.execute.mockResolvedValue(refused({ code: 'e-invoice.connection-pending', message: 'A connection request is still pending.', field: 'channel' } as TypedError));
    const { user } = open();
    await screen.findByRole('button', { name: 'Connect' });

    await send(user, 'Connect', 'We start');

    expect(await screen.findByText(/A connection request is still pending\./)).toBeInTheDocument();
  });

  it('a request that was not answered is sent again with the same id', async () => {
    const client = given([status(connection())]);
    client.execute.mockRejectedValueOnce(new Error('The network did not answer.'));
    const { user } = open();
    await screen.findByRole('button', { name: 'Connect' });
    await send(user, 'Connect', 'We start');
    expect(await screen.findByRole('alert')).toBeInTheDocument();

    await user.click(screen.getAllByRole('button', { name: 'Connect' }).at(-1)!);

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(2));
    const [first, second] = client.execute.mock.calls;
    expect(second![1]).toEqual(first![1]);
  });
});
