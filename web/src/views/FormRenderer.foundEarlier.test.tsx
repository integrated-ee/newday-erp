import { act, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router';
import { HttpApiClient } from '../api/http';
import type { CommandMeta } from '../contracts/types';
import { approvalServer } from '../test/approvalServer';
import { commandIdField, fakeClient, result } from '../test/fixtures';
import { renderIn } from '../test/render';
import { FormRenderer } from './FormRenderer';

// #812, third review of #871 (major, minor 3): other content after lost answers. Every lost send is looked up first. One
// found committed is told on the form as it is: "What you sent before was saved as PR-… Your changes since then were
// not.", with the changes kept on the form (which is not clean, so leaving asks) and nothing sent; another that was not
// found may still wait, and the same notice says so. A lookup the server refuses before the kernel (a typed 503) or that
// fails sends nothing. The same content again is the retry, answered as "already done". From the reviewer's probes
// Probe.several.test.tsx and Probe.found.test.tsx, with their findings turned into assertions.

const post: CommandMeta = {
  name: 'probe.post',
  module: 'probe',
  label: { en: 'Post it', et: 'Kinnita' },
  simulate: true,
  scopes: [],
  fields: [commandIdField, { name: 'note', type: 'text', required: true, label: { en: 'Note', et: 'Märkus' } }],
};

const settle = () =>
  act(async () => {
    await new Promise((r) => setTimeout(r, 40));
  });

function open(hold: (note: string) => boolean = () => false) {
  const client = fakeClient();
  const server = approvalServer(client, {
    hold: (_c, p) => hold(String(p.note)),
    committed: (_name, payload) => result({ status: 'committed', commandId: String(payload.commandId), numbers: [{ series: 'PR', number: `PR-${String(payload.note)}`, preview: false }] }),
  });
  const dirty = vi.fn();
  const utils = renderIn(
    <MemoryRouter>
      <FormRenderer command={post} client={client} companyId="co-1" width={1280} simulateDelay={0} onDirtyChange={dirty} />
    </MemoryRouter>,
  );
  return { client, server, dirty, ...utils };
}

type Opened = ReturnType<typeof open>;
const note = () => screen.getByRole('textbox', { name: /^Note/ });

async function type({ user }: Pick<Opened, 'user'>, text: string) {
  await user.clear(note());
  await user.type(note(), text);
  await user.tab();
  await settle();
}

/** Presses Post and waits until the form has its answer (the button is on again, or the result page shows). */
async function press({ user }: Pick<Opened, 'user'>) {
  await user.click(screen.getByRole('button', { name: 'Post it' }));
  await waitFor(
    () => {
      const button = screen.queryByRole('button', { name: 'Post it' });
      if (button) expect(button).toBeEnabled();
    },
    { timeout: 4000 },
  );
  await settle();
}

const sentNotes = (o: Pick<Opened, 'client'>) => o.client.execute.mock.calls.map(([, p]) => String(p.note));
const NO_ANSWER = /No answer from the server, so the result is unknown/;

describe('#812 every lost send is looked up before other content goes out (third review of #871)', () => {
  it('A held and lost, B committed and lost, then C: B is told as saved, A as possibly waiting, and C is not sent', async () => {
    const o = open((n) => n.startsWith('12000'));
    await type(o, '12000 A');
    o.server.loseNextAnswer();
    await press(o);
    await type(o, '1200 B');
    o.server.loseNextAnswer();
    await press(o);
    expect(screen.getByText(NO_ANSWER)).toBeInTheDocument();

    await type(o, '1200 C');
    await press(o);

    expect(sentNotes(o)).toEqual(['12000 A', '1200 B']);
    const notice = await screen.findByText(/What you sent before was saved as PR-1200 B\. Your changes since then were not\./);
    expect(notice).toHaveTextContent('Another send whose answer was lost may have been saved, or may still wait for approval: see the queue.');
    expect(notice).toHaveFocus();
    expect(note()).toHaveValue('1200 C');
    expect(o.dirty).toHaveBeenLastCalledWith(true);

    // Told now: pressed again, C goes, and nothing is said again of what was told.
    await press(o);
    expect(sentNotes(o)).toEqual(['12000 A', '1200 B', '1200 C']);
    expect(await screen.findByText('PR-1200 C')).toBeInTheDocument();
    expect(screen.queryByText(/may still wait for approval/)).not.toBeInTheDocument();
  });

  it('the lookup gets a typed 503 over HTTP: nothing is sent and the refusal shows; once the server is back the commit is found', async () => {
    const kept = new Map<string, string>();
    let unavailable = false;
    let loseNext = false;
    const json = (status: number, body: unknown) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
    const http = new HttpApiClient({
      baseUrl: '',
      getToken: async () => 't',
      fetch: (async (url: string, init: RequestInit) => {
        const p = JSON.parse(String(init.body)) as Record<string, unknown>;
        const id = String(p.commandId);
        if (String(url).endsWith('/simulate')) {
          if (unavailable) {
            unavailable = false;
            return json(503, { code: 'tenant.check-unavailable', message: 'The tenant check could not run; try again.' });
          }
          const note = kept.get(id);
          return json(200, note === undefined ? { status: 'simulated' } : { status: 'simulated', duplicate: true, numbers: [{ series: 'PR', number: `PR-${note}` }] });
        }
        if (!kept.has(id)) kept.set(id, String(p.note));
        const answered = json(200, { status: 'committed', numbers: [{ series: 'PR', number: `PR-${kept.get(id)}` }] });
        if (loseNext) {
          loseNext = false;
          throw new TypeError('Failed to fetch');
        }
        return answered;
      }) as unknown as typeof fetch,
    });
    Object.assign(http, { catalog: { version: '1', commands: [post], queries: [] } });
    const execute = vi.fn(http.execute.bind(http));
    const client = Object.assign(fakeClient(), { simulate: http.simulate.bind(http), execute });
    const { user } = renderIn(
      <MemoryRouter>
        <FormRenderer command={post} client={client as never} companyId="co-1" width={1280} simulateDelay={0} />
      </MemoryRouter>,
    );
    await type({ user }, 'Invoice for 100');
    loseNext = true;
    await press({ user });
    await type({ user }, 'Invoice for 100, ref 7');

    unavailable = true;
    await press({ user });

    expect(execute.mock.calls.map(([, p]) => String(p.note)), 'nothing sent after the 503').toEqual(['Invoice for 100']);
    expect(await screen.findByText('The tenant check could not run; try again.')).toBeInTheDocument();
    expect(note()).toHaveValue('Invoice for 100, ref 7');

    await press({ user });
    expect(await screen.findByText('What you sent before was saved as PR-Invoice for 100. Your changes since then were not.')).toBeInTheDocument();
    expect(execute).toHaveBeenCalledTimes(1);
  });

  it('the lookup fails three times: nothing is sent; once it works, the change goes and the earlier one may still wait', async () => {
    const o = open();
    await type(o, 'A');
    o.server.failNextExecute();
    await press(o);
    await type(o, 'B');
    for (let i = 0; i < 3; i++) {
      o.server.failNextSimulate();
      await press(o);
      expect(screen.getByText(NO_ANSWER)).toBeInTheDocument();
    }
    expect(sentNotes(o)).toEqual(['A']);

    await press(o);

    expect(sentNotes(o)).toEqual(['A', 'B']);
    expect(await screen.findByText('PR-B')).toBeInTheDocument();
    expect(screen.getByText('What you sent before, whose answer was lost, may have been saved, or may still wait for approval: see the queue.')).toBeInTheDocument();
  });

  it('A lost after its commit, B stopped by a failed lookup, back to A: the retry of A is answered as done before', async () => {
    const o = open();
    await type(o, 'A');
    o.server.loseNextAnswer();
    await press(o);
    await type(o, 'B');
    o.server.failNextSimulate();
    await press(o);
    await type(o, 'A');

    await press(o);

    expect(sentNotes(o)).toEqual(['A', 'A']);
    const [first, second] = o.server.executedIds();
    expect(second).toBe(first);
    expect(await screen.findByText('Already done by an earlier send; nothing new was done.')).toBeInTheDocument();
    expect(screen.queryByText(/Your changes since then were not/)).not.toBeInTheDocument();
  });

  it('A never arrived and its retry was refused by a rule; corrected to B, B goes', async () => {
    const o = open();
    await type(o, 'A');
    o.server.failNextExecute();
    await press(o);
    const inner = o.client.execute.getMockImplementation()!;
    o.client.execute.mockImplementationOnce(async () => result({ status: 'refused', errors: [{ code: 'some.rule', message: 'Not allowed.' }] }));
    await press(o);
    expect(await screen.findByText('Not allowed.')).toBeInTheDocument();
    o.client.execute.mockImplementation(inner);

    await type(o, 'B');
    await press(o);

    expect(sentNotes(o)).toEqual(['A', 'A', 'B']);
    expect(await screen.findByText('PR-B')).toBeInTheDocument();
  });

  it('the notice and the kept change make the form unclean, so leaving asks; a new entry clears it', async () => {
    const o = open();
    await type(o, 'A');
    o.server.loseNextAnswer();
    await press(o);
    await type(o, 'A2');
    await press(o);
    await screen.findByText(/What you sent before was saved as PR-A\./);
    expect(o.dirty).toHaveBeenLastCalledWith(true);

    // Sent again, the change goes as a new entry: two records, as the person chose after being told.
    await press(o);
    expect(await screen.findByText('PR-A2')).toBeInTheDocument();
    expect(sentNotes(o)).toEqual(['A', 'A2']);
    await waitFor(() => expect(o.dirty).toHaveBeenLastCalledWith(false));
    await o.user.click(screen.getByRole('button', { name: 'Start a new one' }));
    expect(screen.queryByText(/What you sent before/)).not.toBeInTheDocument();
  });
});
