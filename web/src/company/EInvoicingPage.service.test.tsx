import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { act, screen, waitFor } from '@testing-library/react';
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

// Spec docs/specs/e-invoice-channel-seams.md 24a, 24f and 24g after the review of #84: which of the operator's services a
// request is for, a channel that cannot receive, and readings that fail.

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
/** Presses the button; the command needs a reason, which the page asks for before or after that, and the last button of the name sends it. */
async function send(user: UserEvent, name: string, reason: string, reasonLabel = 'Reason') {
  if (!screen.queryByRole('textbox', { name: new RegExp(`^${reasonLabel}`) })) await user.click(await screen.findByRole('button', { name }));
  await user.type(await screen.findByRole('textbox', { name: new RegExp(`^${reasonLabel}`) }), reason);
  await user.click(screen.getAllByRole('button', { name }).at(-1)!);
}

describe('the service a request is for', () => {
  it.each([
    ['live', 'en', 'Connect', 'The request goes to the operator’s live service.', 'Reason'],
    ['test', 'en', 'Connect', 'The request goes to the operator’s test service.', 'Reason'],
    ['live', 'en', 'Disconnect', 'The request goes to the operator’s live service.', 'Reason'],
    ['live', 'et', 'Ühenda operaatoriga', 'Taotlus läheb operaatori päris teenusele.', 'Põhjus'],
    ['local', 'en', 'Connect', 'The request goes to the local stand-in. No operator is asked.', 'Reason'],
  ] as const)('is named in the dialog and sent with the request (%s, %s, %s)', async (environment, locale, name, text, reasonLabel) => {
    const client = given([status(connection(), { environment })]);
    const { user } = open(locale);
    await user.click(await screen.findByRole('button', { name }));
    expect(screen.getByText(text)).toBeInTheDocument();

    await send(user, name, 'We start', reasonLabel);

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    expect(client.execute.mock.calls[0]![1]).toMatchObject({ environment });
  });

  it('after a refusal the dialog names the service the channel has now, and the next request is for that one', async () => {
    const client = given([status(connection()), status(connection(), { environment: 'live' })]);
    client.execute.mockResolvedValueOnce(refused({ code: 'e-invoice.environment-not-confirmed', message: 'Another environment.', field: 'environment' } as TypedError));
    const { user } = open();
    await send(user, 'Connect', 'We start');
    expect(await screen.findByText('The request goes to the operator’s live service.')).toBeInTheDocument();

    await user.click(screen.getAllByRole('button', { name: 'Connect' }).at(-1)!);

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(2));
    const [first, second] = client.execute.mock.calls.map(([, payload]) => payload);
    expect([first!.environment, second!.environment]).toEqual(['test', 'live']);
  });

  it.each([true, false])('says when the earlier connection was made at the other service (%s)', async (connectedElsewhere) => {
    given([status(connection({ connectedElsewhere }), { environment: 'live' })]);
    open();

    expect(await screen.findByText('Not connected')).toBeInTheDocument();
    expect(screen.queryAllByText('It was made at the operator’s other service and does not count here.')).toHaveLength(connectedElsewhere ? 1 : 0);
    expect(screen.getByRole('button', { name: 'Connect' })).toBeEnabled();
  });
});

describe('a connection for another number', () => {
  const OTHER = connection({ registrationNumber: '12345678', connectedForAnotherNumber: true });

  it.each([
    ['en', 'Connect', 'The connection for the registration number 12345678 will no longer be shown here. Its agreement may go on and cost money. End that connection first.'],
    ['et', 'Ühenda operaatoriga', 'Registrikoodi 12345678 ühendust siin enam ei näidata. Selle leping võib edasi kehtida ja raha maksta. Lõpeta enne see ühendus.'],
  ] as const)('connecting the present number says what becomes of it, and is not blocked (%s)', async (locale, name, text) => {
    const client = given([status(OTHER, { registrationNumber: '87654321' })]);
    const { user } = open(locale);
    await user.click(await screen.findByRole('button', { name }));
    expect(screen.getByText(text)).toBeInTheDocument();

    await send(user, name, 'We start', locale === 'en' ? 'Reason' : 'Põhjus');

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    expect(client.execute.mock.calls[0]![1]).toMatchObject({ registrationNumber: '87654321' });
  });

  it.each([
    ['Connect', connection({ connected: true, registrationNumber: '87654321' })],
    ['Disconnect', OTHER],
    ['End that connection', OTHER],
  ])('"%s" does not say it when nothing goes out of sight', async (name, conn) => {
    given([status(conn, { registrationNumber: '87654321' })]);
    const { user } = open();
    await user.click(await screen.findByRole('button', { name }));

    expect(await screen.findByRole('dialog')).toBeInTheDocument();
    expect(screen.queryByText(/will no longer be shown/)).toBeNull();
  });

  it.each(['Connect', 'Disconnect'])('"%s" of a company without a number names an empty one, never none', async (name) => {
    const client = given([status(connection(), { registrationNumber: null })]);
    const { user } = open();
    await screen.findByRole('button', { name });

    await send(user, name, 'We start');

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    expect(client.execute.mock.calls[0]![1].registrationNumber).toBe('');
  });
});

describe('a channel that cannot receive', () => {
  it('is connected for sending only', async () => {
    const client = given([status(connection(), { receives: false })]);
    const { user } = open();
    await user.click(await screen.findByRole('button', { name: 'Connect' }));
    const box = screen.getByRole('checkbox', { name: 'Send only' });
    expect(box).toBeChecked();
    expect(box).toBeDisabled();

    await send(user, 'Connect', 'We start');

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    expect(client.execute.mock.calls[0]![1]).toMatchObject({ sendOnly: true });
  });
});

describe('readings after a request', () => {
  it('after no answer the state is read before the request can be sent again', async () => {
    const client = given([status(connection())]);
    client.execute.mockRejectedValueOnce(new Error('The network did not answer.'));
    const { user } = open();
    await screen.findByRole('button', { name: 'Connect' });
    let answer: (rows: Row[]) => void = () => {};
    client.query.mockImplementationOnce(() => new Promise((resolve) => (answer = resolve)));
    const before = asked(client);

    await send(user, 'Connect', 'We start');

    await waitFor(() => expect(asked(client)).toBe(before + 1));
    const again = () => screen.getAllByRole('button', { name: 'Connect' }).at(-1)!;
    expect(again()).toBeDisabled();
    await act(async () => answer([status(connection({ pending: 'connect' }))]));
    expect(await screen.findByRole('alert')).toBeInTheDocument();
    expect(again()).toBeEnabled();
    expect(screen.getByText(/waiting for the operator/i)).toBeInTheDocument();
  });

  it('after a refusal the state is read before the request can be sent again', async () => {
    const client = given([status(connection())]);
    client.execute.mockResolvedValue(refused({ code: 'e-invoice.environment-not-confirmed', message: 'Another environment.', field: 'environment' } as TypedError));
    const { user } = open();
    await screen.findByRole('button', { name: 'Connect' });
    let answer: (rows: Row[]) => void = () => {};
    client.query.mockImplementationOnce(() => new Promise((resolve) => (answer = resolve)));

    await send(user, 'Connect', 'We start');

    expect(await screen.findByText(/Another environment\./)).toBeInTheDocument();
    const again = () => screen.getAllByRole('button', { name: 'Connect' }).at(-1)!;
    expect(again()).toBeDisabled();
    await act(async () => answer([status(connection(), { environment: 'live' })]));
    await waitFor(() => expect(again()).toBeEnabled());
    expect(screen.getByText('The request goes to the operator’s live service.')).toBeInTheDocument();
    expect(screen.getByText(/Another environment\./)).toBeInTheDocument();
  });

  it.each(['refused', 'no answer'])('a reading that fails keeps the last state and the error in the dialog (%s)', async (how) => {
    const client = given([status(connection())]);
    if (how === 'refused') client.execute.mockResolvedValue(refused({ code: 'e-invoice.connection-pending', message: 'Still pending.', field: 'channel' } as TypedError));
    else client.execute.mockRejectedValue(new Error('The network did not answer.'));
    const { user } = open();
    await screen.findByRole('button', { name: 'Connect' });
    client.query.mockRejectedValue(new Error('The network did not answer.'));

    await send(user, 'Connect', 'We start');

    expect(await screen.findByText(/could not be read/)).toBeInTheDocument();
    expect(screen.getByText('Not connected')).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: /^Reason/ })).toHaveValue('We start');
    if (how === 'refused') expect(screen.getByText(/Still pending\./)).toBeInTheDocument();
    else expect(screen.getByRole('alert')).toBeInTheDocument();
  });

  it('a reading that works again takes the note away', async () => {
    const client = given([status(connection({ pending: 'connect' }))]);
    const { user } = open();
    const check = await screen.findByRole('button', { name: 'Check again' });
    client.query.mockRejectedValueOnce(new Error('The network did not answer.'));
    await user.click(check);
    expect(await screen.findByText(/could not be read/)).toBeInTheDocument();

    await user.click(check);

    await waitFor(() => expect(screen.queryByText(/could not be read/)).toBeNull());
  });
});
