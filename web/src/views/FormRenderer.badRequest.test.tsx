import { act, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router';
import { HttpApiClient } from '../api/http';
import type { CommandMeta } from '../contracts/types';
import { commandIdField, fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { FormRenderer } from './FormRenderer';

// #812, fourth review of #871 (1): the lookup of a send whose answer was lost is answered 400 when the contract does not
// take that payload now. The server checks the contract before it looks up the command id, so a 400 tells nothing of
// what it keeps: the server may have been upgraded since it took the send. The corrected content goes, and the form says
// that the earlier send may have been saved, or may still wait for approval. Without a lost answer, a 400 is only a
// refusal, and nothing more is said. The real HttpApiClient over a stand-in server, from the reviewer's probe
// Probe.badRequest.test.tsx, with its findings turned into assertions.

const post: CommandMeta = {
  name: 'probe.post',
  module: 'probe',
  label: { en: 'Post it', et: 'Kinnita' },
  simulate: true,
  scopes: [],
  fields: [
    commandIdField,
    { name: 'price', type: 'text', required: true, label: { en: 'Price', et: 'Hind' } },
    { name: 'lines', type: 'lines', required: false, label: { en: 'Lines', et: 'Read' }, fields: [{ name: 'description', type: 'text', required: false, label: { en: 'Description', et: 'Kirjeldus' } }] },
  ],
};

const MAY_HAVE_BEEN_SAVED = 'What you sent before, whose answer was lost, may have been saved, or may still wait for approval: see the queue.';
const settle = () => act(async () => { await new Promise((r) => setTimeout(r, 40)); });
/** Waits as long as a loaded machine may need: a press runs a lookup, a simulation and the execute. */
const patiently = { timeout: 4000 };

/**
 * A server that takes at most four decimals in the price once it is `strict` (CommandReader's scale rule, a 400 before
 * the kernel). `upgradeOnLoss`: it takes the first execute, loses its answer and comes back strict. `loseOnTheWay`: the
 * first execute never arrives.
 */
function server({ strict, upgradeOnLoss = false, loseOnTheWay = false }: { strict: boolean; upgradeOnLoss?: boolean; loseOnTheWay?: boolean }) {
  const kept = new Map<string, string>();
  const executed: string[] = [];
  let checks = strict;
  let lose = upgradeOnLoss || loseOnTheWay;
  const json = (status: number, body: unknown) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
  const http = new HttpApiClient({
    baseUrl: '',
    getToken: async () => 't',
    fetch: (async (url: string, init: RequestInit) => {
      const p = JSON.parse(String(init.body)) as Record<string, unknown>;
      const simulate = String(url).endsWith('/simulate');
      const id = String(p.commandId);
      if (!simulate && lose && loseOnTheWay) {
        lose = false;
        throw new TypeError('Failed to fetch');
      }
      if (checks && (String(p.price).split('.')[1] ?? '').length > 4) {
        return json(400, { errors: [{ code: 'contract.invalid-payload', message: 'price has more than 4 decimals; round it before sending.', field: 'price', rule: 'scale' }] });
      }
      const duplicate = kept.has(id);
      if (!simulate) {
        kept.set(id, String(p.price));
        executed.push(String(p.price));
      }
      if (!simulate && lose) {
        lose = false;
        checks = true;
        throw new TypeError('Failed to fetch');
      }
      return json(200, { planId: id, mode: simulate ? 'simulate' : 'execute', committed: !simulate, duplicate, succeeded: true, steps: [], errors: [], warnings: [], policy: null });
    }) as unknown as typeof fetch,
  });
  Object.assign(http, { catalog: { version: '1', commands: [post], queries: [] } });
  const client = Object.assign(fakeClient(), { simulate: http.simulate.bind(http), execute: http.execute.bind(http) });
  return { client, kept, executed };
}

function open(client: ReturnType<typeof fakeClient>) {
  const { user } = renderIn(
    <MemoryRouter>
      <FormRenderer command={post} client={client as never} companyId="co-1" width={1280} simulateDelay={0} />
    </MemoryRouter>,
  );
  const price = async (text: string) => {
    const field = screen.getByRole('textbox', { name: /^Price/ });
    await user.clear(field);
    await user.type(field, text);
    await user.tab();
    await settle();
  };
  const press = async () => {
    await user.click(screen.getByRole('button', { name: 'Post it' }));
    await settle();
  };
  return { price, press };
}

describe('#812 a lookup answered 400 tells nothing of the earlier send (fourth review of #871)', () => {
  it('taken by the server before an upgrade, its answer lost: the correction goes, and the form says the earlier one may have been saved', async () => {
    const s = server({ strict: false, upgradeOnLoss: true });
    const form = open(s.client);
    await form.price('10.123456');
    await form.press();
    await form.press();
    await form.price('10.1235');

    await form.press();

    expect(s.executed, 'the earlier one was taken before the upgrade; the correction is the second').toEqual(['10.123456', '10.1235']);
    expect(await screen.findByText('Done', {}, patiently)).toBeInTheDocument();
    expect(screen.getByText(MAY_HAVE_BEEN_SAVED)).toBeInTheDocument();
  });

  it('lost on its way out, and the contract never took it: the correction goes, and the form cannot tell, so it says the same', async () => {
    const s = server({ strict: true, loseOnTheWay: true });
    const form = open(s.client);
    await form.price('10.123456');
    await form.press();
    await form.press();
    await form.price('10.1235');

    await form.press();

    expect(s.executed).toEqual(['10.1235']);
    expect(await screen.findByText('Done', {}, patiently)).toBeInTheDocument();
    expect(screen.getByText(MAY_HAVE_BEEN_SAVED)).toBeInTheDocument();
  });

  it('control: nothing lost, a plain 400 and then the correction: posted, and nothing is said of an earlier send', async () => {
    const s = server({ strict: true });
    const form = open(s.client);
    await form.price('10.123456');
    await form.press();
    expect((await screen.findAllByText(/price has more than 4 decimals/, {}, patiently)).length, 'the refusal is shown').toBeGreaterThan(0);
    await form.price('10.1235');

    await form.press();

    expect(s.executed).toEqual(['10.1235']);
    expect(await screen.findByText('Done', {}, patiently)).toBeInTheDocument();
    expect(screen.queryByText(/whose answer was lost/)).not.toBeInTheDocument();
  });
});
