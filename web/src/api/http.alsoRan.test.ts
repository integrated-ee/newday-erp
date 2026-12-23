import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { HttpApiClient } from './http';

/*
 * Spec docs/specs/approval-review-card.md, increment A2 (#116), written with the implementation: a person's approval commits
 * the stored commands with its own. The answer names them, and the contracts are read again when one of them changed what
 * the company may use, as when the person sends such a command (feature-flags FF43).
 */

interface Metadata {
  commands: { name: string }[];
}

const metadata = JSON.parse(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')) as Metadata;
const contracts = { ...metadata, commands: metadata.commands.filter((c) => c.name === 'approval.approve') };

/** What the client makes of an answer with these steps, and how often it read the contracts after it. */
async function answered(send: 'execute' | 'simulate', commands: readonly string[], fields: Record<string, unknown>) {
  let read = 0;
  const steps = commands.map((command, i) => ({ command, commandId: `step-${i}`, succeeded: true, events: [], records: [], journalEntries: [], numbers: [], warnings: [], errors: [] }));
  const fetch = async (url: string) => {
    if (url === '/contracts') read++;
    const body = url === '/contracts' ? contracts : { mode: send, succeeded: true, duplicate: false, steps, errors: [], warnings: [], ...fields };
    return new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } });
  };
  const client = new HttpApiClient({ baseUrl: '', getToken: async () => 'token', fetch: fetch as unknown as typeof globalThis.fetch });
  await client.getContracts();
  const { alsoRan } = await client[send]('approval.approve', { approvalId: 'a', commandId: 'c' }, 'demo');
  return { alsoRan, readAgain: read - 1 };
}

describe('what an approval carried out', () => {
  it('is named in the answer: each command once, without the approval itself', async () => {
    const { alsoRan } = await answered('execute', ['approval.approve', 'sales.post-invoice', 'attachment.add', 'sales.post-invoice'], { committed: true });
    expect(alsoRan).toEqual(['sales.post-invoice', 'attachment.add']);
  });

  it('is not said when there was nothing else', async () => {
    expect((await answered('execute', ['approval.approve'], { committed: true })).alsoRan).toBeUndefined();
  });

  it.each([
    ['feature.enable', 1],
    ['release-ring.set', 1],
    ['customer.create', 0],
  ])('%s: the contracts are read again %i times', async (command, times) => {
    expect((await answered('execute', ['approval.approve', command], { committed: true })).readAgain).toBe(times);
  });

  it('is nothing yet in a simulation, nor while it is held itself', async () => {
    const commands = ['approval.approve', 'feature.enable'];
    const nothing = { alsoRan: undefined, readAgain: 0 };
    expect(await answered('simulate', commands, { committed: false })).toEqual(nothing);
    expect(await answered('execute', commands, { committed: false, policy: { approvalId: 'b' } })).toEqual(nothing);
  });
});
