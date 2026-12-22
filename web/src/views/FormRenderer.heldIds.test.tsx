import { act, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router';
import type { CommandMeta, CommandResult } from '../contracts/types';
import { commandIdField, fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { FormRenderer } from './FormRenderer';

// #812, review of #871 (majors 1, 2, minor 6, major 7): after a post is held for approval the form binds its command id
// to exactly what was sent. Preview and Post use that id for the same payload and a new id for any other; an approval
// the approver rejected, or an id the server holds for another payload, is never sent again; a lost answer keeps the
// binding. From the reviewer's probe (Probe.heldForm.test.tsx), with its assertions turned to the wanted behaviour.

/**
 * A stand-in for the server's policy engine, as measured on the InMemoryKernel: the approval is bound to the command id
 * and the payload without provenance; simulate judges a used id as execute does.
 */
type Approval = { id: string; payload: string; status: 'pending' | 'rejected' | 'approved'; reason: string | undefined };
function policyServer(refuse: (p: Record<string, unknown>) => boolean = () => false) {
  const approvals = new Map<string, Approval>();
  const executed: { note: unknown; commandId: string; answer: string }[] = [];
  const simulatedIds: { note: unknown; commandId: string; answer: string }[] = [];
  let failNext = false;
  const bare = (p: Record<string, unknown>) => {
    const { provenance: _omit, ...rest } = p;
    return JSON.stringify(rest);
  };
  const base = (p: Record<string, unknown>, status: CommandResult['status'] = 'simulated'): CommandResult => ({
    status,
    commandId: String(p.commandId),
    events: [],
    journalLines: [],
    numbers: [],
    errors: [],
    warnings: [],
  });
  const refused = (p: Record<string, unknown>, code: string): CommandResult => ({
    ...base(p, 'refused'),
    errors: [{ code, message: `refused: ${code}`, field: code === 'probe.refused' ? 'note' : null, rule: null, suggestion: null }],
  });
  const decide = (kind: 'simulate' | 'execute', p: Record<string, unknown>): CommandResult => {
    const id = String(p.commandId);
    const existing = approvals.get(id);
    if (existing) {
      if (existing.payload !== bare(p)) return refused(p, 'kernel.command-id-reused');
      if (existing.status === 'rejected') return refused(p, 'approval.rejected');
      if (existing.status === 'approved') return kind === 'simulate' ? base(p) : base(p, 'committed');
      return kind === 'simulate' ? base(p) : { ...base(p, 'pending-approval'), approvalId: existing.id };
    }
    if (refuse(p)) return refused(p, 'probe.refused');
    if (kind === 'simulate') return base(p);
    const approval: Approval = { id: `approval-${approvals.size + 1}`, payload: bare(p), status: 'pending', reason: (p.provenance as { reason?: string } | undefined)?.reason };
    approvals.set(id, approval);
    return { ...base(p, 'pending-approval'), approvalId: approval.id };
  };
  const answerOf = (r: CommandResult) => (r.status === 'refused' ? r.errors.map((e) => e.code).join(',') : r.status === 'pending-approval' ? String(r.approvalId) : r.status);
  const client = fakeClient();
  client.simulate.mockImplementation(async (_n, p) => {
    const r = decide('simulate', p);
    simulatedIds.push({ note: p.note, commandId: String(p.commandId), answer: answerOf(r) });
    return r;
  });
  client.execute.mockImplementation(async (_n, p) => {
    if (failNext) {
      failNext = false;
      executed.push({ note: p.note, commandId: String(p.commandId), answer: 'no answer' });
      throw new TypeError('Failed to fetch');
    }
    const r = decide('execute', p);
    executed.push({ note: p.note, commandId: String(p.commandId), answer: answerOf(r) });
    return r;
  });
  return {
    client,
    approvals,
    executed,
    simulated: simulatedIds,
    reject: () => approvals.forEach((a) => (a.status = a.status === 'pending' ? 'rejected' : a.status)),
    approve: () => approvals.forEach((a) => (a.status = a.status === 'pending' ? 'approved' : a.status)),
    failNextExecute: () => (failNext = true),
    /** Every answer the server gave, simulate and execute: none may say the id was reused. */
    answers: () => [...simulatedIds, ...executed].map((c) => c.answer),
  };
}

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

const WAITING = /Waiting for approval/;
const EARLIER = 'What you sent earlier still waits for approval; the changes since are not part of it.';
const EARLIER_TOO = 'What you sent before the last change still waits for approval too.';

const note = () => screen.getByRole('textbox', { name: /^Note/ });
const button = () => screen.getByRole('button', { name: 'Post it' });
const settle = () =>
  act(async () => {
    await new Promise((r) => setTimeout(r, 40));
  });

function open(server: ReturnType<typeof policyServer>, command: CommandMeta = post, onDirtyChange?: (dirty: boolean) => void) {
  return renderIn(
    <MemoryRouter>
      <FormRenderer command={command} client={server.client} companyId="co-1" width={1280} simulateDelay={0} {...(onDirtyChange ? { onDirtyChange } : {})} />
    </MemoryRouter>,
  );
}

async function type(user: ReturnType<typeof renderIn>['user'], text: string) {
  await user.clear(note());
  await user.type(note(), text);
  await user.tab();
  await settle();
}

async function postIt(user: ReturnType<typeof renderIn>['user']) {
  await user.click(button());
  await settle();
}

const idsOf = (calls: { note: unknown; commandId: string }[], text: string) => [...new Set(calls.filter((c) => c.note === text).map((c) => c.commandId))];

describe('#812 the form after a hold: command ids bound to what was sent', () => {
  it('posted again unchanged: the same id, so the same approval; the notice stays', async () => {
    const server = policyServer();
    const { user } = open(server);
    await type(user, 'A');
    await postIt(user);
    expect(await screen.findByText(WAITING)).toBeInTheDocument();

    await postIt(user);

    expect(server.executed.map((c) => c.answer)).toEqual(['approval-1', 'approval-1']);
    expect(idsOf(server.executed, 'A')).toHaveLength(1);
    expect(server.approvals.size).toBe(1);
    expect(screen.getByText(WAITING)).toBeInTheDocument();
  });

  it('edited after the hold: the preview and the post use a new id, never the held one; the notice says the earlier one waits too', async () => {
    const server = policyServer();
    const { user } = open(server);
    await type(user, 'A');
    await postIt(user);
    await screen.findByText(WAITING);

    await type(user, 'B');
    // The live preview of the edit is not refused for the held id.
    expect(document.querySelector('aside.preview')?.textContent ?? '').not.toMatch(/command-id-reused/);
    expect(screen.getByText(EARLIER)).toBeInTheDocument();

    await postIt(user);

    expect(server.answers()).not.toContain('kernel.command-id-reused');
    expect(server.executed.map((c) => c.answer)).toEqual(['approval-1', 'approval-2']);
    expect(idsOf(server.executed, 'B')).not.toEqual(idsOf(server.executed, 'A'));
    expect(screen.getByText(WAITING)).toBeInTheDocument();
    expect(screen.getByText(EARLIER_TOO)).toBeInTheDocument();
  });

  it('rejected, posted again, then corrected: the rejection is told once, and each correction is a new approval under a new id', async () => {
    const server = policyServer();
    const { user } = open(server);
    await type(user, 'A');
    await postIt(user);
    await screen.findByText(WAITING);
    server.reject();

    await postIt(user);
    expect(server.executed.at(-1)?.answer).toBe('approval.rejected');
    expect(screen.queryByText(WAITING), 'a rejected approval no longer waits').not.toBeInTheDocument();

    await type(user, 'A corrected');
    await postIt(user);
    await type(user, 'A corrected twice');
    await postIt(user);

    expect(server.answers()).not.toContain('kernel.command-id-reused');
    expect(server.executed.map((c) => c.answer)).toEqual(['approval-1', 'approval.rejected', 'approval-2', 'approval-3']);
    const [a, corrected, twice] = [idsOf(server.executed, 'A'), idsOf(server.executed, 'A corrected'), idsOf(server.executed, 'A corrected twice')];
    expect(new Set([...a, ...corrected, ...twice]).size).toBe(3);
    expect(screen.getByText(WAITING)).toBeInTheDocument();
    expect(screen.getByText(EARLIER_TOO)).toBeInTheDocument();
  });

  it('rejected, then posted unchanged twice: the second time is a new request under a new id', async () => {
    const server = policyServer();
    const { user } = open(server);
    await type(user, 'A');
    await postIt(user);
    await screen.findByText(WAITING);
    server.reject();

    await postIt(user);
    await postIt(user);

    expect(server.executed.map((c) => c.answer)).toEqual(['approval-1', 'approval.rejected', 'approval-2']);
    expect(idsOf(server.executed, 'A')).toHaveLength(2);
  });

  it('a network failure on posting again keeps the binding: the retry is the same approval, an edit a new one', async () => {
    const server = policyServer();
    const { user } = open(server);
    await type(user, 'A');
    await postIt(user);
    await screen.findByText(WAITING);

    server.failNextExecute();
    await postIt(user);
    expect(screen.getByText(/No answer from the server/)).toBeInTheDocument();
    await postIt(user);

    await type(user, 'B');
    await postIt(user);
    await postIt(user);

    expect(server.answers()).not.toContain('kernel.command-id-reused');
    expect(server.executed.map((c) => c.answer)).toEqual(['approval-1', 'no answer', 'approval-1', 'approval-2', 'approval-2']);
    expect(idsOf(server.executed, 'A')).toHaveLength(1);
    expect(idsOf(server.executed, 'B')).toHaveLength(1);
    expect(server.approvals.size).toBe(2);
  });

  it('A held, B refused, A again: A is the same approval; while B is refused the notice says A still waits', async () => {
    const server = policyServer((p) => p.note === 'B');
    const { user } = open(server);
    await type(user, 'A');
    await postIt(user);
    await screen.findByText(WAITING);

    await type(user, 'B');
    await postIt(user);
    expect(screen.getAllByText(/refused: probe\.refused/).length).toBeGreaterThan(0);
    expect(screen.getByText(EARLIER)).toBeInTheDocument();

    await type(user, 'A');
    await postIt(user);

    expect(server.answers()).not.toContain('kernel.command-id-reused');
    expect(server.approvals.size).toBe(1);
    expect(server.executed.filter((c) => c.note === 'A').map((c) => c.answer)).toEqual(['approval-1', 'approval-1']);
    expect(idsOf(server.executed, 'A')).toHaveLength(1);
    expect(screen.getByText(WAITING)).toBeInTheDocument();
  });

  it('A held, B refused by the server on execute, A again: still the same approval for A', async () => {
    // B passes the simulation and only the execute refuses it: its id was bound to it and is unbound by the refusal.
    const server = policyServer();
    const { user } = open(server);
    await type(user, 'A');
    await postIt(user);
    await screen.findByText(WAITING);

    const decideExecute = server.client.execute.getMockImplementation()!;
    server.client.execute.mockImplementation(async (name, p, company) =>
      p.note === 'B'
        ? { status: 'refused', commandId: String(p.commandId), events: [], journalLines: [], numbers: [], errors: [{ code: 'probe.late', message: 'refused late', field: null, rule: null, suggestion: null }], warnings: [] }
        : decideExecute(name, p, company),
    );
    await type(user, 'B');
    await postIt(user);
    await type(user, 'A');
    await postIt(user);

    expect(server.approvals.size).toBe(1);
    expect(server.executed.filter((c) => c.note === 'A').map((c) => c.answer)).toEqual(['approval-1', 'approval-1']);
  });

  it('only the reason corrected after a hold: a new payload, a new approval with the new reason; the earlier one is told', async () => {
    const server = policyServer();
    const { user } = open(server, { ...post, requiresReason: true });
    await type(user, 'A');
    const reason = screen.getByRole('textbox', { name: /^Reason/ });
    await user.type(reason, 'first reason');
    await postIt(user);
    await screen.findByText(WAITING);

    await user.clear(reason);
    await user.type(reason, 'corrected reason');
    await postIt(user);

    expect(server.answers()).not.toContain('kernel.command-id-reused');
    expect([...server.approvals.values()].map((a) => a.reason)).toEqual(['first reason', 'corrected reason']);
    expect(screen.getByText(WAITING)).toBeInTheDocument();
    expect(screen.getByText(EARLIER_TOO)).toBeInTheDocument();
  });

  it('an ordinary refusal keeps the id for the corrected retry, as before', async () => {
    const server = policyServer();
    let first = true;
    const decideExecute = server.client.execute.getMockImplementation()!;
    server.client.execute.mockImplementation(async (name, p, company) => {
      if (first) {
        first = false;
        return { status: 'refused', commandId: String(p.commandId), events: [], journalLines: [], numbers: [], errors: [{ code: 'probe.late', message: 'refused late', field: 'note', rule: null, suggestion: null }], warnings: [] };
      }
      return decideExecute(name, p, company);
    });
    const { user } = open(server);
    await type(user, 'A');
    await postIt(user);
    await type(user, 'A fixed');
    await postIt(user);

    const ids = server.client.execute.mock.calls.map(([, p]) => p.commandId);
    expect(ids).toHaveLength(2);
    expect(ids[1]).toBe(ids[0]);
  });

  it('approved, then posted again unchanged: the same id, answered as committed; the next identical entry is a new one', async () => {
    const server = policyServer();
    const onDone = vi.fn();
    const { user } = renderIn(
      <MemoryRouter>
        <FormRenderer command={post} client={server.client} companyId="co-1" width={1280} simulateDelay={0} onDone={onDone} />
      </MemoryRouter>,
    );
    await type(user, 'A');
    await postIt(user);
    await screen.findByText(WAITING);
    server.approve();

    await postIt(user);
    await waitFor(() => expect(onDone).toHaveBeenCalledTimes(1));
    const first = server.client.execute.mock.calls.map(([, p]) => p.commandId);
    expect(new Set(first).size).toBe(1);

    await user.click(await screen.findByRole('button', { name: 'Start a new one' }));
    await type(user, 'A');
    await postIt(user);
    const all = server.client.execute.mock.calls.map(([, p]) => p.commandId);
    expect(all).toHaveLength(3);
    expect(all[2], 'a new entry after a commit is a new command').not.toBe(all[0]);
  });

  it('the notice is focused (and so in view) each time a hold is answered', async () => {
    const server = policyServer();
    const { user } = open(server);
    await type(user, 'A');
    await postIt(user);
    const notice = (await screen.findByText(WAITING)).closest('[role="status"]');
    await waitFor(() => expect(document.activeElement).toBe(notice));

    note().focus();
    await postIt(user);
    await waitFor(() => expect(document.activeElement).toBe(screen.getByText(WAITING).closest('[role="status"]')));
  });

  it('dirty follows what was sent: clean after the hold, dirty after an edit, clean again when it is back', async () => {
    const server = policyServer();
    const onDirtyChange = vi.fn();
    const { user } = open(server, post, onDirtyChange);
    await type(user, 'A');
    expect(onDirtyChange).toHaveBeenLastCalledWith(true);
    await postIt(user);
    await screen.findByText(WAITING);
    expect(onDirtyChange).toHaveBeenLastCalledWith(false);
    await type(user, 'B');
    expect(onDirtyChange).toHaveBeenLastCalledWith(true);
    await type(user, 'A');
    expect(onDirtyChange).toHaveBeenLastCalledWith(false);
  });
});
