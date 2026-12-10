import { act, screen, waitFor } from '@testing-library/react';
import { useState } from 'react';
import type { ApiClient, Company } from '../api/client';
import { ApiError } from '../api/http';
import { MESSAGES } from '../i18n/messages';
import type { CommandMeta, ContractCatalog } from '../contracts/types';
import { contractCatalog, deferred, fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { SessionProvider, useSession } from './session';

// docs/specs/ui-permissions.md U66, U67 (#244): the session's `permitted` follows the server's list of what the person
// may run in the active company (GET /me/commands), not the token's scopes. Every offer in the app (palette, list New
// button, record actions, next-step buttons) asks `permitted`, so this is where the list must arrive. A role can be
// granted for one company only: switching company asks again.

const command = (name: string, scopes: string[]): CommandMeta => ({ name, module: name.split('.')[0]!, label: { en: name, et: name }, fields: [], simulate: true, scopes });

const catalog: ContractCatalog = {
  ...contractCatalog,
  commands: [
    command('sales.post-invoice', ['sales.post']),
    command('bank-statement.import', ['payment.post']),
    command('payment.record-received', ['payment.post']),
  ],
};
const companies: Company[] = [
  { id: 'demo', name: 'Demo OÜ', baseCurrency: 'EUR' },
  { id: 'other', name: 'Other AS', baseCurrency: 'EUR' },
];

const state: { client: ReturnType<typeof fakeClient> & { getMyCommands: ReturnType<typeof vi.fn<NonNullable<ApiClient['getMyCommands']>>> } } = {
  client: undefined as never,
};

vi.mock('../api/http', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../api/http')>()),
  HttpApiClient: vi.fn(function HttpApiClient() {
    return state.client;
  }),
}));
vi.mock('../auth/AuthProvider', () => ({
  useAuth: () => ({
    service: { getUser: async () => null },
    signInAgain: async () => {},
    // The token covers both payment.post commands and sales.post.
    user: { id: 'p-1', name: 'Dev Accountant', email: 'accountant@dev', tenant: 'dev', scopes: ['sales.post', 'payment.post'], accessToken: 'dev:accountant@dev' },
  }),
}));

function newClient(lists: Record<string, string[] | Error | (() => Promise<string[]>)>) {
  const client = fakeClient();
  client.getContracts.mockResolvedValue(catalog);
  client.listCompanies.mockResolvedValue(companies);
  const getMyCommands = vi.fn<NonNullable<ApiClient['getMyCommands']>>(async (companyId: string) => {
    const list = lists[companyId];
    if (list instanceof Error) throw list;
    if (typeof list === 'function') return list();
    return list ?? [];
  });
  state.client = Object.assign(client, { getMyCommands });
  return state.client;
}

/** Shows what the session permits, and offers a company switch. */
function Probe() {
  const session = useSession();
  const names = ['sales.post-invoice', 'bank-statement.import', 'payment.record-received'];
  return (
    <>
      <p data-testid="company">{session.company.id}</p>
      <ul>
        {names.map((n) => (
          <li key={n} data-testid={n}>
            {session.permitted ? String(session.permitted(n)) : 'no permitted'}
          </li>
        ))}
      </ul>
      <button type="button" onClick={() => session.switchCompany('other')}>
        Switch
      </button>
      <button type="button" onClick={() => session.switchCompany('demo')}>
        Back
      </button>
    </>
  );
}

const shown = (name: string) => screen.getByTestId(name).textContent;

beforeEach(() => window.localStorage.clear());

describe('SessionProvider: permitted from GET /me/commands (U66, U67)', () => {
  it('U66: permits the listed commands only, though the token covers bank-statement.import', async () => {
    const client = newClient({ demo: ['payment.record-received', 'sales.post-invoice'] });

    renderIn(
      <SessionProvider apiBaseUrl="/api">
        <Probe />
      </SessionProvider>,
    );

    await screen.findByTestId('company');
    await waitFor(() => expect(shown('bank-statement.import')).toBe('false'));
    expect(shown('sales.post-invoice')).toBe('true');
    expect(shown('payment.record-received')).toBe('true');
    expect(client.getMyCommands).toHaveBeenCalledWith('demo');
  });

  it('U66: nothing is offered before the list arrives (the app is still loading)', async () => {
    const pending = deferred<string[]>();
    const client = newClient({});
    client.getMyCommands.mockImplementation(() => pending.promise);

    renderIn(
      <SessionProvider apiBaseUrl="/api">
        <Probe />
      </SessionProvider>,
    );

    await waitFor(() => expect(client.getMyCommands).toHaveBeenCalledWith('demo'));
    expect(screen.queryByTestId('company'), 'the session must not render its children before the list').not.toBeInTheDocument();

    await act(async () => pending.resolve(['sales.post-invoice']));
    await waitFor(() => expect(shown('sales.post-invoice')).toBe('true'));
    expect(shown('bank-statement.import')).toBe('false');
  });

  it('U66, U81: when the read answers 404 (an older server), the token scopes decide as before', async () => {
    newClient({ demo: new ApiError('GET /me/commands failed (404).', 404) });

    renderIn(
      <SessionProvider apiBaseUrl="/api">
        <Probe />
      </SessionProvider>,
    );

    await screen.findByTestId('company');
    await waitFor(() => expect(shown('bank-statement.import')).toBe('true'));
    expect(shown('sales.post-invoice')).toBe('true');
  });

  it('U67: switching company asks for that company and permits what it lists', async () => {
    const client = newClient({ demo: ['payment.record-received', 'sales.post-invoice'], other: ['bank-statement.import'] });

    const { user } = renderIn(
      <SessionProvider apiBaseUrl="/api">
        <Probe />
      </SessionProvider>,
    );
    await screen.findByTestId('company');
    await waitFor(() => expect(shown('sales.post-invoice')).toBe('true'));

    await user.click(screen.getByRole('button', { name: 'Switch' }));

    await waitFor(() => expect(screen.getByTestId('company').textContent).toBe('other'));
    await waitFor(() => expect(shown('bank-statement.import')).toBe('true'));
    expect(shown('sales.post-invoice')).toBe('false');
    expect(client.getMyCommands).toHaveBeenCalledWith('other');
  });
});

/** A child with its own state (a half-filled form): it must survive a company switch. */
function Draft() {
  const [text, setText] = useState('');
  return (
    <label>
      Draft
      <input value={text} onChange={(e) => setText(e.target.value)} />
    </label>
  );
}

describe('SessionProvider: a company switch keeps the app mounted (U80)', () => {
  it('the half-filled child keeps its state, no Loading replaces it, and nothing is permitted until the new list answers', async () => {
    const pending = deferred<string[]>();
    newClient({ demo: ['sales.post-invoice'], other: () => pending.promise });

    const { user } = renderIn(
      <SessionProvider apiBaseUrl="/api">
        <Probe />
        <Draft />
      </SessionProvider>,
    );
    await waitFor(() => expect(shown('sales.post-invoice')).toBe('true'));
    await user.type(screen.getByRole('textbox', { name: 'Draft' }), 'Consulting, Nov');

    await user.click(screen.getByRole('button', { name: 'Switch' }));

    await waitFor(() => expect(screen.getByTestId('company').textContent).toBe('other'));
    expect(screen.getByRole('textbox', { name: 'Draft' }), 'the page stays mounted with what was typed').toHaveValue('Consulting, Nov');
    expect(screen.queryByText(/^Loading/), 'Loading is for the first load only').not.toBeInTheDocument();
    for (const name of ['sales.post-invoice', 'bank-statement.import', 'payment.record-received']) {
      expect(shown(name), `${name} before the new list answers`).toBe('false');
    }

    await act(async () => pending.resolve(['bank-statement.import']));
    await waitFor(() => expect(shown('bank-statement.import')).toBe('true'));
    expect(shown('sales.post-invoice')).toBe('false');
    expect(screen.getByRole('textbox', { name: 'Draft' })).toHaveValue('Consulting, Nov');
  });
});

describe('SessionProvider: only a 404 falls back to the scopes (U81)', () => {
  it.each([
    ['a 503', () => new ApiError('GET /me/commands failed (503).', 503)],
    ['a network failure', () => new TypeError('Failed to fetch')],
  ])('%s offers nothing (not the scope rule)', async (_what, failure) => {
    newClient({ demo: failure() });

    renderIn(
      <SessionProvider apiBaseUrl="/api">
        <Probe />
      </SessionProvider>,
    );

    await waitFor(() => expect(state.client.getMyCommands).toHaveBeenCalledWith('demo'));
    // The session may show its own failure state; if it shows the probe, nothing may be permitted.
    await new Promise((r) => setTimeout(r, 50));
    for (const name of ['sales.post-invoice', 'bank-statement.import', 'payment.record-received']) {
      const item = screen.queryByTestId(name);
      if (item) expect(item.textContent, name).not.toBe('true');
    }
  });

  it('a 503 on a switch is not remembered: switching to that company again asks again, and the later answer is used', async () => {
    let otherCalls = 0;
    const client = newClient({
      demo: ['sales.post-invoice'],
      other: async () => {
        otherCalls += 1;
        if (otherCalls === 1) throw new ApiError('GET /me/commands failed (503).', 503);
        return ['payment.record-received'];
      },
    });

    const { user } = renderIn(
      <SessionProvider apiBaseUrl="/api">
        <Probe />
      </SessionProvider>,
    );
    await waitFor(() => expect(shown('sales.post-invoice')).toBe('true'));

    await user.click(screen.getByRole('button', { name: 'Switch' }));
    await waitFor(() => expect(otherCalls).toBe(1));
    await waitFor(() => expect(screen.getByTestId('company').textContent).toBe('other'));
    for (const name of ['sales.post-invoice', 'bank-statement.import', 'payment.record-received']) {
      expect(shown(name), `${name} after the failed read`).toBe('false');
    }

    await user.click(screen.getByRole('button', { name: 'Back' }));
    await waitFor(() => expect(shown('sales.post-invoice')).toBe('true'));
    await user.click(screen.getByRole('button', { name: 'Switch' }));

    await waitFor(() => expect(otherCalls).toBe(2));
    await waitFor(() => expect(shown('payment.record-received')).toBe('true'));
    expect(client.getMyCommands).toHaveBeenCalledWith('other');
  });

  it.each([
    ['en', 'Try again'],
    ['et', MESSAGES.et['app.retry']],
  ] as const)('the first list failing (503) shows a notice with %s "%s"; it reads the list again and then offers it', async (locale, tryAgain) => {
    let demoCalls = 0;
    newClient({
      demo: async () => {
        demoCalls += 1;
        if (demoCalls === 1) throw new ApiError('GET /me/commands failed (503).', 503);
        return ['sales.post-invoice'];
      },
    });

    const { user } = renderIn(
      <SessionProvider apiBaseUrl="/api">
        <Probe />
      </SessionProvider>,
      locale,
    );

    const button = await screen.findByRole('button', { name: tryAgain });
    expect(button).toBeVisible();
    expect(demoCalls).toBe(1);
    for (const name of ['sales.post-invoice', 'bank-statement.import', 'payment.record-received']) {
      const item = screen.queryByTestId(name);
      if (item) expect(item.textContent, `${name} before Try again`).not.toBe('true');
    }

    await user.click(button);

    await waitFor(() => expect(demoCalls).toBe(2));
    await waitFor(() => expect(shown('sales.post-invoice')).toBe('true'));
    expect(shown('bank-statement.import')).toBe('false');
    expect(screen.queryByRole('button', { name: tryAgain }), 'the notice is gone once the list is read').not.toBeInTheDocument();
  });
});
