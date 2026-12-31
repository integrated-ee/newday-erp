/*
 * The life of one approval card (spec docs/specs/approval-review-card.md, "The decision", RV22 to RV65; #116): it reads the
 * request, works out what approving it does, and sends the person's answer. What was seen is what is approved (decision 14),
 * an approval has one command id for as long as the card is open (decision 15), and no answer is never told as a failure:
 * the card reads where the request stands and says that (decision 16).
 */
import { useCallback, useEffect, useRef, useState } from 'react';
import { useNavigate } from 'react-router';
import type { Approval, ApprovalsClient } from '../api/approvals';
import type { ApiClient } from '../api/client';
import { ApiError } from '../api/http';
import { useAuth } from '../auth/AuthProvider';
import type { CommandResult, LocalizedText, TypedError } from '../contracts/types';
import { landingAfterCommit } from '../shell/landing';
import { useSession } from '../shell/session';
import { oneId, outcomeOf, useBoundIds } from '../views/commandIds';
import { QUEUE_HREF } from '../widgets/ApprovalNotice';
import type { Changed } from './ChangedTable';
import { compareEffects } from './compareEffects';
import type { ShownEffect } from './Effect';
import type { Rejection } from './RejectQuestion';

/** What the card knows of the effect. */
export type EffectState =
  | { kind: 'working' }
  /** No answer came: nobody knows what the approval would do. */
  | { kind: 'failed' }
  /** It would be refused: `now` as the books are, for want of a `right`, as the person must `sign-in` again, or as the company is `archived`. */
  | { kind: 'refused'; why: 'now' | 'right' | 'sign-in' | 'archived'; errors: readonly TypedError[] }
  | { kind: 'shown'; effect: ShownEffect; changed: Changed | null };

/**
 * What the card says of an answer that got no answer: it looks, the request still waits, or it cannot look either. Somebody who
 * sees no effect is also told here that it cannot look after a refusal, or that the company was archived since the card was opened.
 */
export type Told = 'checking' | 'approval-waits' | 'rejection-waits' | 'unknown' | 'archived';

/** What came of a press: it takes the focus, as the pressed button may be gone. */
export type Outcome = 'told' | 'effect' | 'answer';

/** What the queue says when the person comes back to it with the request answered. */
export interface Answered {
  companyId: string;
  outcome: 'approved' | 'rejected' | 'withdrawn';
  title: Partial<LocalizedText>;
  /** The page of what the approval made, when its answer named one. */
  path?: string;
}

type Refused = Extract<EffectState, { kind: 'refused' }> & { result: CommandResult };

/** What the server made of something that was sent, when it did not do it. */
type NotDone =
  | Refused
  /**
   * The request may be answered: it waits no longer, or one inside it does not, or the company was archived since, maybe by
   * this request. When it still waits, the `refusal` says why nothing was done.
   */
  | { kind: 'look'; refusal?: Refused }
  | { kind: 'no-answer' }
  /** The app shows Sign in, and comes back to the card. */
  | { kind: 'signed-out' };

/** `archived` tells whether the app knows the company to be archived. */
function replyOf(result: CommandResult, archived: boolean): NotDone | { kind: 'done'; result: CommandResult } {
  const { errors, gatewayStatus = 422 } = result;
  const has = (code: string) => errors.some((error) => error.code === code);
  if (result.status !== 'refused') return { kind: 'done', result };
  if (gatewayStatus >= 500 || gatewayStatus === 429) return { kind: 'no-answer' };
  const why = has('company.archived') ? 'archived' : has('kernel.recent-sign-in-required') || has('kernel.signed-in-person-required') ? 'sign-in' : gatewayStatus === 403 ? 'right' : 'now';
  const refusal: Refused = { kind: 'refused', why, errors, result };
  return has('approval.not-pending') || (why === 'archived' && !archived) ? { kind: 'look', refusal } : refusal;
}

/** How long the effect stands on the card, once it is another one, before it can be approved: a second press was for the one before (RVA43). */
const MOMENT = 1_000;

const isSignedOut = (error: unknown) => error instanceof ApiError && error.status === 401;
const lost = (error: unknown): NotDone => ({ kind: isSignedOut(error) ? 'signed-out' : 'no-answer' });

/** `const here = live()` before a call: `here()` is false once the card was left, and its answer is for nobody. */
function useLive() {
  const life = useRef(0);
  useEffect(() => {
    life.current++;
    return () => {
      life.current++;
    };
  }, []);
  return useCallback(() => {
    const now = life.current;
    return () => life.current === now;
  }, []);
}

export function useApproval(client: ApiClient & ApprovalsClient, approvalId: string) {
  const { catalog, company, permitted, foundCommitted } = useSession();
  const { user } = useAuth();
  const navigate = useNavigate();
  const live = useLive();
  const [commandId] = useState(oneId);
  const rejectionIds = useBoundIds(oneId);

  /** Undefined until it is read; null when this company has no such request. */
  const [request, setRequest] = useState<Approval | null>();
  const [readFailed, setReadFailed] = useState(false);
  const [effect, setEffect] = useState<EffectState>({ kind: 'working' });
  /** The changed effect that has stood there for a moment. */
  const [settled, setSettled] = useState<EffectState | null>(null);
  const [told, setTold] = useState<Told | null>(null);
  const [busy, setBusy] = useState<'approve' | 'reject' | 'look' | null>(null);
  const [outcome, setOutcome] = useState<{ of: Outcome } | null>(null);

  // One thing at a time, also for two clicks before the page is drawn again; nothing more once the request is answered.
  const locked = useRef(false);
  const left = useRef(false);
  /** Whether the person pressed anything here: then an answer of theirs is told as just given. */
  const pressed = useRef(false);
  /** The last answer of theirs that nothing came back to: it may still arrive. */
  const unanswered = useRef<'approve' | 'reject' | null>(null);
  /** The refusal that made the card look at the request: *Try again* looks for the same reason when it could not be read. */
  const lookedFor = useRef<Refused | undefined>(undefined);

  const tell = (what: Told): Outcome => {
    setTold(what);
    return 'told';
  };
  const show = (state: EffectState): Outcome => {
    setEffect(state);
    return 'effect';
  };

  const load = useCallback(async () => {
    const here = live();
    setReadFailed(false);
    try {
      const found = await client.getApproval(approvalId, company.id);
      if (here()) setRequest(found);
    } catch (error) {
      if (here() && !isSignedOut(error)) setReadFailed(true);
    }
  }, [live, client, approvalId, company.id]);
  useEffect(() => void load(), [load]);

  const simulate = async (): Promise<NotDone | { kind: 'effect'; effect: ShownEffect }> => {
    try {
      const { result, steps } = await client.simulateApproval({ approvalId, commandId }, company.id);
      // A duplicate is what the server keeps under the card's id: its approval was carried out.
      if (result.duplicate) return { kind: 'look' };
      const reply = replyOf(result, company.archived === true);
      return reply.kind === 'done' ? { kind: 'effect', effect: { steps, warnings: result.warnings, at: new Date().toISOString() } } : reply;
    } catch (error) {
      return lost(error);
    }
  };

  const send = async (command: string, payload: Record<string, unknown>) => {
    try {
      return replyOf(await client.execute(command, payload, company.id), company.archived === true);
    } catch (error) {
      return lost(error);
    }
  };

  /** Back to the queue, which says what became of the request (decision 17). */
  const leave = (kind: Answered['outcome'], title: Answered['title'], result?: CommandResult): undefined => {
    if (left.current) return;
    left.current = true;
    const answered: Answered = { companyId: company.id, outcome: kind, title, path: result && landingAfterCommit(result, catalog.records ?? [], company.id)?.path };
    void navigate(QUEUE_HREF, { state: { answered } });
  };

  // Whoever may approve sees the effect: the simulation is the approver's (decision 5).
  const approves = request?.status === 'pending' && (!request.own || request.ownMayApprove) && (permitted?.('approval.approve') ?? true);

  /** Reads where the request stands and says it. `refusal` is what the answer was refused with, when it was. */
  const look = async (here: () => boolean, refusal?: Refused): Promise<Outcome | undefined> => {
    lookedFor.current = refusal;
    let found: Approval | null;
    try {
      found = await client.getApproval(approvalId, company.id);
    } catch (error) {
      if (!here() || isSignedOut(error)) return undefined;
      // Whoever sees no effect is told beside the actions.
      return unanswered.current || !approves ? tell('unknown') : show({ kind: 'failed' });
    }
    if (!here()) return undefined;
    setTold(null);
    setRequest(found);
    if (found === null) return undefined;
    const mine = pressed.current && found.decidedBy?.id === user?.id;
    // What ran, by this request or another one, though no answer said so: the app reads what it changed (RVA44). The effect
    // also has the commands of the requests that this one approves.
    const ran = found.status === 'approved' ? [...found.steps, ...(effect.kind === 'shown' ? effect.effect.steps : [])].map((step) => step.command) : [];
    if (refusal?.why === 'archived') ran.push('company.archive');
    if (ran.length > 0) foundCommitted?.([...new Set(ran)], mine);
    if (found.status !== 'pending') return mine ? leave(found.status === 'approved' ? 'approved' : found.own ? 'withdrawn' : 'rejected', found.labels) : 'answer';
    // It waits, so the refusal is about a request inside this one, or about the company.
    if (refusal) return refusal.why === 'archived' && !approves ? tell('archived') : show(refusal);
    return unanswered.current ? tell(unanswered.current === 'approve' ? 'approval-waits' : 'rejection-waits') : show({ kind: 'failed' });
  };

  /** Works out what the approval does as the books are now. */
  const workOut = async (here: () => boolean): Promise<Outcome | undefined> => {
    setEffect({ kind: 'working' });
    const reply = await simulate();
    if (!here() || reply.kind === 'signed-out') return undefined;
    if (reply.kind === 'look') return look(here, reply.refusal);
    return show(reply.kind === 'effect' ? { ...reply, kind: 'shown', changed: null } : reply.kind === 'refused' ? reply : { kind: 'failed' });
  };

  // The first time by itself.
  useEffect(() => {
    if (approves) void workOut(live());
  }, [approves]);

  const changed = effect.kind === 'shown' && effect.changed !== null;
  useEffect(() => {
    if (!changed) return undefined;
    const timer = window.setTimeout(() => setSettled(effect), MOMENT);
    return () => window.clearTimeout(timer);
  }, [changed, effect]);
  /** Whether the effect is there to be approved. */
  const canBeApproved = effect.kind === 'shown' && (!changed || settled === effect);

  /** Runs what a press asks for, unless something runs. */
  const act = async (what: 'approve' | 'reject' | 'look', action: (here: () => boolean) => Promise<Outcome | undefined>): Promise<void> => {
    if (locked.current || left.current) return;
    locked.current = true;
    pressed.current = true;
    setBusy(what);
    try {
      const of = await action(live());
      if (of) setOutcome({ of });
    } finally {
      locked.current = false;
      setBusy(left.current ? what : null);
    }
  };

  const approve = async () => {
    if (!canBeApproved) return;
    await act('approve', async (here) => {
      if (!request || effect.kind !== 'shown') return undefined;
      setTold(null);
      const again = await simulate();
      if (!here() || again.kind === 'signed-out') return undefined;
      let reply: ReturnType<typeof replyOf>;
      if (again.kind === 'effect') {
        const changes = compareEffects(effect.effect.steps, again.effect.steps);
        if (changes.length > 0) return show({ kind: 'shown', effect: again.effect, changed: { before: effect.effect, now: again.effect, changes } });
        reply = await send('approval.approve', { approvalId, commandId });
        if (reply.kind === 'no-answer') unanswered.current = 'approve';
        if (!here()) return undefined;
      } else {
        reply = again;
      }
      switch (reply.kind) {
        case 'done':
          return leave('approved', request.labels, reply.result);
        case 'refused':
          return show(reply);
        case 'look':
          return look(here, reply.refusal);
        case 'no-answer':
          // Without an answer to the simulation nothing was sent (RVA25), unless something was before.
          if (!unanswered.current) return show({ kind: 'failed' });
          tell('checking');
          return look(here);
        case 'signed-out':
          return undefined;
      }
    });
  };

  /** Rejects the request, or withdraws the person's own; answers what the server refused that with. */
  const reject = async ({ reason, note }: Rejection): Promise<readonly TypedError[]> => {
    let errors: readonly TypedError[] = [];
    await act('reject', async (here) => {
      if (!request) return undefined;
      setTold(null);
      const said = { approvalId, reason, ...(note.trim() === '' ? {} : { note }) };
      const key = JSON.stringify(said);
      const reply = await send('approval.reject', { commandId: rejectionIds.send(key), ...said });
      if (reply.kind === 'done' || reply.kind === 'refused') rejectionIds.settle(key, outcomeOf(reply.result));
      if (reply.kind === 'no-answer') unanswered.current = 'reject';
      if (!here()) return undefined;
      switch (reply.kind) {
        case 'done':
          return leave(request.own ? 'withdrawn' : 'rejected', request.labels);
        case 'refused':
          errors = reply.errors;
          return undefined;
        case 'look':
          return look(here, reply.refusal);
        case 'no-answer':
          tell('checking');
          return look(here);
        case 'signed-out':
          return undefined;
      }
    });
    return errors;
  };

  /** Works the effect out again, or, when nobody knows what became of an answer, looks where the request stands. */
  const tryAgain = () =>
    act('look', (here) => {
      if (told !== 'unknown') return workOut(here);
      tell('checking');
      return look(here, lookedFor.current);
    });

  return { commandId, request, readFailed, load, effect, canBeApproved, told, busy, outcome, approve, reject, tryAgain };
}
