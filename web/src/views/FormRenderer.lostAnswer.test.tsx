import { act, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router';
import { HttpApiClient } from '../api/http';
import type { CommandMeta } from '../contracts/types';
import { approvalServer } from '../test/approvalServer';
import { commandIdField, fakeClient, result } from '../test/fixtures';
import { renderIn } from '../test/render';
import { FormRenderer } from './FormRenderer';

// #812, second review of #871 (majors 1 and 3): a post whose answer was lost, then other content posted from the same
// form. The lost post may have been committed, and the other content would be a second document: the form first
// simulates the lost payload under its own ids. A duplicate answer is that commit: the form shows it and sends nothing
// else. Otherwise it sends, and says the earlier one may still wait for approval. A lookup that fails sends nothing. And
// a refusal of a retry (the gateway's 503) keeps a held payload's id: pressed again, it is the same approval. From the
// reviewer's probes Probe.lost.test.tsx and Probe.outage.test.tsx, with their findings turned into assertions.

const post: CommandMeta = {
  name: 'probe.post',
  module: 'probe',
  label: { en: 'Post it', et: 'Kinnita' },
  simulate: true,
  scopes: [],
  fields: [
    commandIdField,
    { name: 'note', type: 'text', required: true, label: { en: 'Note', et: 'Märkus' } },
    { name: 'lines', type: 'lines', required: false, label: { en: 'Lines', et: 'Read' }, fields: [{ name: 'description', type: 'text', required: false, label: { en: 'Description', et: 'Kirjeldus' } }] },
  ],
};

const settle = () =>
  act(async () => {
    await new Promise((r) => setTimeout(r, 40));
  });

function open(hold: boolean) {
  const client = fakeClient();
  const server = approvalServer(client, {
    hold: () => hold,
    committed: (_name, payload) => result({ status: 'committed', commandId: String(payload.commandId), numbers: [{ series: 'PR', number: `PR-${String(payload.note)}`, preview: false }] }),
  });
  const utils = renderIn(
    <MemoryRouter>
      <FormRenderer command={post} client={client} companyId="co-1" width={1280} simulateDelay={0} />
    </MemoryRouter>,
  );
  return { client, server, ...utils };
}

type Opened = ReturnType<typeof open>;
const note = () => screen.getByRole('textbox', { name: /^Note/ });

async function type({ user }: Opened, text: string) {
  await user.clear(note());
  await user.type(note(), text);
  await user.tab();
  await settle();
}

async function press({ user }: Opened) {
  await user.click(screen.getByRole('button', { name: 'Post it' }));
  await settle();
}

/** What each execute sent: its note. */
const sentNotes = (o: Opened) => o.client.execute.mock.calls.map(([, p]) => String(p.note));

describe('#812 other content after a lost answer (second review of #871, major 1)', () => {
  // Third review of #871 (major): the change is not shown as done. The form says what the earlier send did and keeps the
  // change, which was not sent.
  it('the lost post was committed: the form says so, keeps the change, and never posts it unasked', async () => {
    const o = open(false);
    await type(o, 'Invoice for 100');
    o.server.loseNextAnswer();
    await press(o);
    expect(await screen.findByText(/Sending again is safe if nothing is changed/)).toBeInTheDocument();

    await type(o, 'Invoice for 100, ref 7');
    await press(o);

    expect(sentNotes(o), 'only the first content was executed').toEqual(['Invoice for 100']);
    const lookups = o.client.simulate.mock.calls.filter(([, p]) => p.commandId === o.client.execute.mock.calls[0]![1].commandId && p.note === 'Invoice for 100');
    expect(lookups.length, 'the lost payload is simulated under its own id').toBeGreaterThan(0);
    expect(await screen.findByText('What you sent before was saved as PR-Invoice for 100. Your changes since then were not.')).toBeInTheDocument();
    expect(note()).toHaveValue('Invoice for 100, ref 7');
    expect(screen.queryByText(/nothing new was done/)).not.toBeInTheDocument();
    expect(screen.queryByText(/may still wait for approval/)).not.toBeInTheDocument();
  });

  it('the lost post never reached the server: the change is posted, and the form says the earlier one may still wait', async () => {
    const o = open(false);
    await type(o, 'Invoice for 100');
    o.server.failNextExecute();
    await press(o);
    await screen.findByText(/Sending again is safe if nothing is changed/);

    await type(o, 'Invoice for 100, ref 7');
    await press(o);

    expect(sentNotes(o)).toEqual(['Invoice for 100', 'Invoice for 100, ref 7']);
    const [first, second] = o.server.executedIds();
    expect(second).not.toBe(first);
    expect(await screen.findByText('PR-Invoice for 100, ref 7')).toBeInTheDocument();
    expect(screen.getByText('What you sent before, whose answer was lost, may have been saved, or may still wait for approval: see the queue.')).toBeInTheDocument();
    expect(screen.queryByText(/nothing new was done/)).not.toBeInTheDocument();
  });

  it('the lost post waits for approval: the change goes as a new request, and the notice says the earlier one may wait too', async () => {
    const o = open(true);
    await type(o, 'Invoice for 100');
    o.server.loseNextAnswer();
    await press(o);

    await type(o, 'Invoice for 100, ref 7');
    await press(o);

    expect(await o.server.answers()).toEqual(['no answer', 'approval-2']);
    expect(await screen.findByText(/What you sent before, whose answer was lost, may have been saved, or may wait for approval too\./)).toBeInTheDocument();
  });

  it('told once: the next change after that is not looked up again', async () => {
    const o = open(true);
    await type(o, 'A');
    o.server.loseNextAnswer();
    await press(o);
    await type(o, 'B');
    await press(o);
    const lookupsBefore = o.client.simulate.mock.calls.filter(([, p]) => p.note === 'A').length;

    await type(o, 'C');
    await press(o);

    expect(o.client.simulate.mock.calls.filter(([, p]) => p.note === 'A').length).toBe(lookupsBefore);
    expect(await o.server.answers()).toEqual(['no answer', 'approval-2', 'approval-3']);
  });

  it('the lookup fails: nothing is sent, and the form says the result is unknown', async () => {
    const o = open(false);
    await type(o, 'Invoice for 100');
    o.server.failNextExecute();
    await press(o);
    await type(o, 'Invoice for 100, ref 7');

    // The change's own simulation has run on leaving the field; the next simulation is the lookup.
    o.server.failNextSimulate();
    await press(o);

    expect(sentNotes(o), 'the change is not executed').toEqual(['Invoice for 100']);
    expect(await screen.findByText(/No answer from the server/)).toBeInTheDocument();
  });

  it('the same content after a lost answer is the retry: no lookup, the same id, and the commit is told as nothing new', async () => {
    const o = open(false);
    await type(o, 'Invoice for 100');
    o.server.loseNextAnswer();
    await press(o);
    const simulations = o.client.simulate.mock.calls.length;

    await press(o);

    const [first, second] = o.server.executedIds();
    expect(second).toBe(first);
    expect(o.client.simulate.mock.calls.length, 'nothing is looked up').toBe(simulations);
    expect(await screen.findByText('Already done by an earlier send; nothing new was done.')).toBeInTheDocument();
  });
});

describe('#812 a refusal of a retry keeps a held id (second review of #871, major 3)', () => {
  it('held, a typed 503 on the next press, pressed again unchanged: the same approval, one request in the queue', async () => {
    // The real HttpApiClient over a stand-in server: held, then one typed 503 (the server answers so while the identity
    // store cannot be read), then the server is back.
    const approvals = new Map<string, string>();
    let down = false;
    const answers: string[] = [];
    const json = (status: number, body: unknown) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
    const http = new HttpApiClient({
      baseUrl: '',
      getToken: async () => 't',
      fetch: (async (url: string, init: RequestInit) => {
        const p = JSON.parse(String(init.body)) as Record<string, unknown>;
        const simulate = String(url).endsWith('/simulate');
        if (down) {
          answers.push('503');
          return json(503, { code: 'tenancy.check-unavailable', message: 'The identity store could not be read.' });
        }
        const id = String(p.commandId);
        if (!simulate && !approvals.has(id)) approvals.set(id, `approval-${approvals.size + 1}`);
        if (!simulate) answers.push(approvals.get(id)!);
        return json(200, {
          planId: id,
          mode: simulate ? 'simulate' : 'execute',
          committed: false,
          duplicate: false,
          succeeded: true,
          steps: [],
          errors: [],
          warnings: [],
          policy: { level: 'approval-required', approvalId: approvals.get(id) ?? 'approval-preview' },
        });
      }) as unknown as typeof fetch,
    });
    Object.assign(http, { catalog: { version: '1', commands: [post], queries: [] } });
    const client = Object.assign(fakeClient(), { simulate: http.simulate.bind(http), execute: http.execute.bind(http) });
    const { user } = renderIn(
      <MemoryRouter>
        <FormRenderer command={post} client={client as never} companyId="co-1" width={1280} simulateDelay={0} />
      </MemoryRouter>,
    );
    const pressIt = async () => {
      await user.click(screen.getByRole('button', { name: 'Post it' }));
      await settle();
    };
    await user.type(screen.getByRole('textbox', { name: /^Note/ }), 'A');
    await user.tab();
    await settle();
    await pressIt();
    await screen.findByText(/Waiting for approval/);

    down = true;
    await pressIt();
    expect(screen.getByText(/Waiting for approval/), 'the approval still waits').toBeInTheDocument();
    down = false;
    await pressIt();

    await waitFor(() => expect(answers).toEqual(['approval-1', '503', 'approval-1']));
    expect(approvals.size, 'one request waits for the same content').toBe(1);
  });
});
