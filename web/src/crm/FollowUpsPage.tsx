import * as Dialog from '@radix-ui/react-dialog';
import { useCallback, useEffect, useId, useMemo, useState, type FormEvent, type ReactNode } from 'react';
import { Link } from 'react-router';
import type { ApiClient } from '../api/client';
import { isPlanClient, type PlanBody, type PlanClient } from '../api/plans';
import type { TypedError } from '../contracts/types';
import { companyToday, formatDate } from '../format/date';
import { useI18n } from '../i18n';
import type { MessageKey } from '../i18n/messages';
import { useSession } from '../shell/session';
import { useDocumentTitle } from '../shell/useDocumentTitle';
import { namedIds, placeholderIds, planOutcomeOf, useBoundIds, type NamedIds } from '../views/commandIds';
import { ErrorDisplay } from '../widgets';
import { ApprovalNotice } from '../widgets/ApprovalNotice';
import { ScrollBox } from '../widgets/ScrollBox';
import { useReturnFocus } from '../widgets/useReturnFocus';
import { NO_AUTOFILL } from '../widgets/noAutofill';

/** A row of `follow-up.list`, as the page reads it. */
interface FollowUpRow {
  id: string;
  targetKind: string;
  targetId: string;
  targetName: string;
  ownerId: string | null;
  ownerName: string | null;
  kind: string;
  reason: string;
  asOf: string;
  targetFollowUpIds: string[];
  /** The opportunity of an opportunity row: a Done logs the interaction on it too (SA62). */
  opportunityId: string | null;
}

/** One target (on one salesperson's list) and its rows, in the list's order. */
interface TargetGroup {
  key: string;
  targetName: string;
  rows: FollowUpRow[];
}

/** The kinds of follow-up (spec sales-assistant section 3). */
const KINDS = [
  'quote-follow-up',
  'quote-expiring',
  'opportunity-overdue',
  'opportunity-idle',
  'order-rhythm',
  'turnover-drop',
  'product-group-lost',
  'key-customer-no-meeting',
  'seasonal',
] as const;

/** The dismissal reason codes (`DismissReason`). */
const DISMISS_REASONS = ['not-interested', 'seasonal', 'wrong-contact', 'no-longer-customer', 'already-handled', 'other'] as const;

/** The interaction kinds a follow-up is completed with (SA61). */
const DONE_KINDS = ['call', 'meeting', 'email'] as const;

/** The most pages of the list one read follows. */
const MAX_PAGES = 20;

const LIST = 'follow-up.list';
const MANAGE_ALL = 'follow-up.manage-all';
const TARGET_CONTACT = 'follow-up.target-contact';

type ActionKind = 'done' | 'snooze' | 'dismiss';
type Action = { kind: ActionKind; row: FollowUpRow };

const ACTION_LABEL: Record<ActionKind, MessageKey> = { done: 'followUps.done', snooze: 'followUps.snooze', dismiss: 'followUps.dismiss' };
const ACTION_DONE: Record<ActionKind, MessageKey> = { done: 'followUps.completed', snooze: 'followUps.snoozed', dismiss: 'followUps.dismissed' };

/** A key as an element id: letters, digits, '-' and '_' only. */
function domId(key: string): string {
  return key.replace(/[^A-Za-z0-9_-]/g, '_');
}

function text(value: unknown): string {
  return typeof value === 'string' ? value : '';
}

function parseRow(raw: Record<string, unknown>): FollowUpRow {
  const id = text(raw.id);
  const ids = Array.isArray(raw.targetFollowUpIds) ? raw.targetFollowUpIds.filter((x): x is string => typeof x === 'string') : [];
  return {
    id,
    targetKind: text(raw.targetKind) || 'customer',
    targetId: text(raw.targetId),
    targetName: text(raw.targetName),
    ownerId: typeof raw.ownerId === 'string' ? raw.ownerId : null,
    ownerName: typeof raw.ownerName === 'string' ? raw.ownerName : null,
    kind: text(raw.kind),
    reason: text(raw.reason),
    asOf: text(raw.asOf),
    targetFollowUpIds: ids.length > 0 ? ids : [id],
    opportunityId: typeof raw.opportunityId === 'string' && raw.opportunityId !== '' ? raw.opportunityId : null,
  };
}

/** Rows grouped by target and salesperson; the list comes in its order (row score, target, score), so groups keep it. */
function groupByTarget(rows: readonly FollowUpRow[]): TargetGroup[] {
  const groups: TargetGroup[] = [];
  const byKey = new Map<string, TargetGroup>();
  for (const row of rows) {
    const key = `${row.targetKind}:${row.targetId}:${row.ownerId ?? ''}`;
    let group = byKey.get(key);
    if (!group) {
      group = { key, targetName: row.targetName, rows: [] };
      byKey.set(key, group);
      groups.push(group);
    }
    group.rows.push(row);
  }
  return groups;
}

async function readList(client: ApiClient, companyId: string, filter: Record<string, string>, signal?: AbortSignal): Promise<FollowUpRow[]> {
  const rows: FollowUpRow[] = [];
  let after: string | undefined;
  for (let i = 0; i < MAX_PAGES; i++) {
    const page = await client.queryPage(LIST, companyId, filter, after, signal);
    rows.push(...page.rows.map(parseRow));
    if (!page.nextAfter) break;
    after = page.nextAfter;
  }
  return rows;
}

/** `yyyy-MM-dd` plus whole days. */
function addDays(isoDate: string, days: number): string {
  const date = new Date(`${isoDate}T00:00:00Z`);
  date.setUTCDate(date.getUTCDate() + days);
  return date.toISOString().slice(0, 10);
}

/** The browser's local time now as a `datetime-local` value. */
function localNow(): string {
  const now = new Date();
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${now.getFullYear()}-${pad(now.getMonth() + 1)}-${pad(now.getDate())}T${pad(now.getHours())}:${pad(now.getMinutes())}`;
}

/**
 * `/crm/follow-ups`: the sales assistant's list of follow-ups (spec docs/specs/sales-assistant.md SA83, SA84, #582).
 * Reads `follow-up.list` (already in the list's order) and shows it grouped by target. "Done" simulates and then
 * executes one plan, `crm.log-interaction` then `follow-up.complete` for every row of the target; "Snooze" and "Not
 * relevant" send one command each the same way. The salesperson column and filter are shown to `follow-up.manage-all`.
 */
export function FollowUpsPage(): React.JSX.Element {
  const { t, locale } = useI18n();
  const session = useSession();
  const { client, company } = session;
  const manageAll = session.operationPermitted ? session.operationPermitted(MANAGE_ALL) : false;
  useDocumentTitle(t('followUps.title'));

  const [ownerId, setOwnerId] = useState('');
  const [kind, setKind] = useState('');
  const [rows, setRows] = useState<FollowUpRow[] | null>(null);
  const [failed, setFailed] = useState(false);
  const [owners, setOwners] = useState<ReadonlyMap<string, { name: string; count: number }>>(new Map());
  const [action, setAction] = useState<Action | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [reloads, setReloads] = useState(0);

  const filter = useMemo(() => {
    const f: Record<string, string> = {};
    if (manageAll && ownerId) f.ownerId = ownerId;
    if (kind) f.kind = kind;
    return f;
  }, [manageAll, ownerId, kind]);

  useEffect(() => {
    const abort = new AbortController();
    setFailed(false);
    readList(client, company.id, filter, abort.signal)
      .then((list) => {
        if (abort.signal.aborted) return;
        setRows(list);
        // The salesperson filter offers everyone an unfiltered read shows, so a filter keeps the other choices.
        if (filter.ownerId === undefined && filter.kind === undefined) {
          const seen = new Map<string, { name: string; count: number }>();
          for (const row of list) {
            if (!row.ownerId) continue;
            const known = seen.get(row.ownerId);
            seen.set(row.ownerId, { name: row.ownerName ?? row.ownerId, count: (known?.count ?? 0) + 1 });
          }
          setOwners(seen);
        }
      })
      .catch((err: unknown) => {
        if (err instanceof DOMException && err.name === 'AbortError') return;
        setFailed(true);
        setRows([]);
      });
    return () => abort.abort();
  }, [client, company.id, filter, reloads]);

  const groups = useMemo(() => groupByTarget(rows ?? []), [rows]);
  const plans = isPlanClient(client) ? client : null;

  const finished = useCallback((message: string) => {
    setAction(null);
    setNotice(message);
    setReloads((n) => n + 1);
  }, []);

  const open = (kindOfAction: ActionKind, row: FollowUpRow) => {
    setNotice(null);
    setAction({ kind: kindOfAction, row });
  };

  const ownerChoices = [...owners.entries()].sort((a, b) => a[1].name.localeCompare(b[1].name, locale));
  const columns = manageAll ? 4 : 3;

  return (
    <section className="page" aria-labelledby="follow-ups-title">
      <h1 id="follow-ups-title" className="page-title">
        {t('followUps.title')}
      </h1>
      <div className="toolbar">
        {manageAll && (
          <label className="field-inline">
            <span>{t('followUps.salesperson')}</span>
            <select {...NO_AUTOFILL} value={ownerId} onChange={(e) => setOwnerId(e.target.value)}>
              <option value="">{t('followUps.everyone')}</option>
              <option value="$unassigned">{t('followUps.unassigned')}</option>
              {ownerChoices.map(([id, owner]) => (
                <option key={id} value={id} aria-label={owner.name}>
                  {`${owner.name} (${owner.count})`}
                </option>
              ))}
            </select>
          </label>
        )}
        <label className="field-inline">
          <span>{t('followUps.kind')}</span>
          <select {...NO_AUTOFILL} value={kind} onChange={(e) => setKind(e.target.value)}>
            <option value="">{t('followUps.allKinds')}</option>
            {KINDS.map((k) => (
              <option key={k} value={k}>
                {t(`followUps.kind.${k}` as MessageKey)}
              </option>
            ))}
          </select>
        </label>
      </div>
      {notice && (
        <p className="notice" role="status">
          {notice}
        </p>
      )}
      {failed && (
        <p className="notice notice-warning" role="alert">
          {t('followUps.loadFailed')}
        </p>
      )}
      {rows === null ? (
        <p className="muted" role="status">
          {t('app.loading')}
        </p>
      ) : groups.length === 0 ? (
        !failed && <p className="muted">{t('followUps.empty')}</p>
      ) : (
        <ScrollBox className="table-scroll" label={t('followUps.title')}>
          <table className="grid">
            <thead>
              <tr>
                <th scope="col">{t('followUps.reason')}</th>
                {manageAll && <th scope="col">{t('followUps.salesperson')}</th>}
                <th scope="col">{t('followUps.asOf')}</th>
                <th scope="col">
                  <span className="visually-hidden">{t('followUps.actions')}</span>
                </th>
              </tr>
            </thead>
            {groups.map((group) => (
              <tbody key={group.key}>
                <tr className="group-row">
                  <th scope="rowgroup" colSpan={columns} id={`follow-up-target-${domId(group.key)}`}>
                    {group.targetName}
                  </th>
                </tr>
                {group.rows.map((row) => (
                  <tr key={row.id}>
                    <td id={`follow-up-${domId(row.id)}`}>{row.reason}</td>
                    {manageAll && <td>{row.ownerName ?? ''}</td>}
                    <td>{row.asOf ? formatDate(row.asOf, locale) : ''}</td>
                    <td className="row-actions">
                      {/* Each button is described by its target and reason, so a screen reader tells the rows apart. */}
                      <button
                        type="button"
                        className="button button-primary"
                        disabled={!plans}
                        aria-describedby={`follow-up-target-${domId(group.key)} follow-up-${domId(row.id)}`}
                        onClick={() => open('done', row)}
                      >
                        {t('followUps.done')}
                      </button>
                      <button
                        type="button"
                        className="button"
                        disabled={!plans}
                        aria-describedby={`follow-up-target-${domId(group.key)} follow-up-${domId(row.id)}`}
                        onClick={() => open('snooze', row)}
                      >
                        {t('followUps.snooze')}
                      </button>
                      <button
                        type="button"
                        className="button"
                        disabled={!plans}
                        aria-describedby={`follow-up-target-${domId(group.key)} follow-up-${domId(row.id)}`}
                        onClick={() => open('dismiss', row)}
                      >
                        {t('followUps.dismiss')}
                      </button>
                      <Link to={`/records/${row.targetKind === 'contact' ? 'contact' : 'customer'}/${encodeURIComponent(row.targetId)}`}>
                        {t(row.targetKind === 'contact' ? 'followUps.openContact' : 'followUps.openCustomer')}
                      </Link>
                    </td>
                  </tr>
                ))}
              </tbody>
            ))}
          </table>
        </ScrollBox>
      )}
      {action && plans && (
        <ActionDialog
          action={action}
          plans={plans}
          client={client}
          companyId={company.id}
          today={companyToday(company.timeZone)}
          onClose={() => setAction(null)}
          onFinished={finished}
        />
      )}
    </section>
  );
}

interface ActionDialogProps {
  action: Action;
  plans: PlanClient;
  client: ApiClient;
  companyId: string;
  today: string;
  onClose: () => void;
  onFinished: (message: string) => void;
}

/** One row action: the dialog builds its plan, simulates it and, when the simulation passes, executes it unchanged. */
function ActionDialog({ action, plans, client, companyId, today, onClose, onFinished }: ActionDialogProps): React.JSX.Element {
  const { t } = useI18n();
  const returnFocus = useReturnFocus(true);
  const formId = useId();
  const [errors, setErrors] = useState<readonly TypedError[]>([]);
  const [busy, setBusy] = useState(false);
  // The plan's ids (its own, its steps' and the interaction's), bound to the input they went out with (#812,
  // commandIds.ts): the same input sent again while it waits for approval is the same plan, so the server answers the
  // same approval; any other input is a new plan, with new ids.
  const planIds = useBoundIds(namedIds);
  /** The plan a policy rule held for a person's approval (#812): the input it was built from; nothing is done yet. */
  const [held, setHeld] = useState<{ key: string; approvalId: string | undefined; earlier: number; shown: number } | null>(null);

  const [doneKind, setDoneKind] = useState<string>('call');
  const [contactId, setContactId] = useState('');
  // Null until the lookup answers.
  const [contacts, setContacts] = useState<{ id: string; label: string }[] | null>(null);
  const [subject, setSubject] = useState('');
  const [occurredAt, setOccurredAt] = useState(localNow);
  const [until, setUntil] = useState(() => addDays(today, 7));
  const [dismissReason, setDismissReason] = useState<string>('not-interested');
  const [reasonText, setReasonText] = useState('');

  const { row } = action;
  useEffect(() => {
    if (action.kind !== 'done') return;
    let live = true;
    client
      .lookup(TARGET_CONTACT, '', companyId, { targetId: row.targetId }, 100)
      .then((options) => {
        if (!live) return;
        setContacts(options.map((o) => ({ id: o.id, label: o.label })));
        setContactId((current) => current || options[0]?.id || '');
      })
      .catch(() => {
        // A failed lookup is not "no contacts": the dialog stays usable and the command says what is missing.
        if (live) setContacts(null);
      });
    return () => {
      live = false;
    };
  }, [action.kind, client, companyId, row.targetId]);

  const title = t(ACTION_LABEL[action.kind]);
  // An interaction is with the target through one of its contacts or the row's opportunity (SA61, SA62): without
  // either, crm.log-interaction would only be refused, so the dialog says so instead.
  const noContacts = action.kind === 'done' && contacts !== null && contacts.length === 0 && row.opportunityId === null;

  /** The plan of the input, with the ids `ids` draws by name (placeholders for the plan's key). */
  function plan(ids: NamedIds): PlanBody {
    if (action.kind === 'done') {
      const interactionId = ids('interaction');
      const log: Record<string, unknown> = {
        commandId: ids('log'),
        interactionId,
        kind: doneKind,
        subject: subject.trim(),
        occurredAt: new Date(occurredAt).toISOString(),
      };
      if (contactId) log.contactId = contactId;
      if (row.opportunityId) log.opportunityId = row.opportunityId;
      return {
        planId: ids('plan'),
        steps: [
          { command: 'crm.log-interaction', input: log },
          { command: 'follow-up.complete', input: { commandId: ids('complete'), followUpIds: [...row.targetFollowUpIds], interactionId } },
        ],
      };
    }
    if (action.kind === 'snooze') {
      return { planId: ids('plan'), steps: [{ command: 'follow-up.snooze', input: { commandId: ids('snooze'), followUpIds: [row.id], until } }] };
    }
    const input: Record<string, unknown> = { commandId: ids('dismiss'), followUpId: row.id, reason: dismissReason };
    // The reason is part of the input: a corrected reason alone is a new plan, with new ids.
    if (reasonText.trim()) input.provenance = { reason: reasonText.trim() };
    return { planId: ids('plan'), steps: [{ command: 'follow-up.dismiss', input }] };
  }

  /** The input as text, equal exactly when the plans are (null while a date cannot be read). */
  function planKey(): string | null {
    try {
      return JSON.stringify(plan(placeholderIds));
    } catch {
      return null;
    }
  }

  async function submit(event: FormEvent) {
    event.preventDefault();
    if (busy) return;
    setBusy(true);
    setErrors([]);
    try {
      const key = JSON.stringify(plan(placeholderIds));
      const body = plan(planIds.for(key));
      const simulated = await plans.simulatePlan(body, companyId);
      if (!simulated.succeeded) {
        // Rejected, or its ids used otherwise: the next send of this input is a new plan.
        if (planOutcomeOf(simulated) === 'spent') planIds.spend(key);
        setHeld((before) => (before && !planIds.isHeld(before.key) ? null : before));
        setErrors(simulated.errors);
        return;
      }
      planIds.send(key);
      const executed = await plans.executePlan(body, companyId);
      planIds.settle(key, planOutcomeOf(executed), executed.approvalId);
      if (executed.succeeded && !executed.committed) {
        // Held for a person's approval (#812, operations-web m3): nothing is done yet; the dialog stays with the input,
        // and sending the same input again asks about the same approval.
        setHeld((before) => ({ key, approvalId: executed.approvalId, earlier: planIds.waitingBesides(key).length, shown: (before?.shown ?? 0) + 1 }));
        return;
      }
      if (!executed.succeeded) {
        setHeld((before) => (before && !planIds.isHeld(before.key) ? null : before));
        setErrors(executed.errors);
        return;
      }
      onFinished(t(ACTION_DONE[action.kind]));
    } catch {
      setErrors([{ code: 'request.failed', message: t('followUps.requestFailed') }]);
    } finally {
      setBusy(false);
    }
  }

  let fields: ReactNode;
  if (action.kind === 'done') {
    fields = (
      <>
        <Field label={t('followUps.interactionKind')} id={`${formId}-kind`}>
          <select {...NO_AUTOFILL} id={`${formId}-kind`} value={doneKind} onChange={(e) => setDoneKind(e.target.value)}>
            {DONE_KINDS.map((k) => (
              <option key={k} value={k}>
                {t(`followUps.interaction.${k}` as MessageKey)}
              </option>
            ))}
          </select>
        </Field>
        <Field label={t('followUps.contact')} id={`${formId}-contact`}>
          <select {...NO_AUTOFILL} id={`${formId}-contact`} value={contactId} onChange={(e) => setContactId(e.target.value)}>
            {row.opportunityId !== null && <option value="">{t('followUps.noContact')}</option>}
            {(contacts ?? []).map((c) => (
              <option key={c.id} value={c.id}>
                {c.label}
              </option>
            ))}
          </select>
        </Field>
        {noContacts && (
          <p className="notice notice-warning" role="note">
            {t('followUps.noContacts')}
          </p>
        )}
        <Field label={t('followUps.subject')} id={`${formId}-subject`}>
          <input {...NO_AUTOFILL} id={`${formId}-subject`} type="text" required value={subject} onChange={(e) => setSubject(e.target.value)} />
        </Field>
        <Field label={t('followUps.when')} id={`${formId}-when`}>
          <input {...NO_AUTOFILL} id={`${formId}-when`} type="datetime-local" required value={occurredAt} onChange={(e) => setOccurredAt(e.target.value)} />
        </Field>
      </>
    );
  } else if (action.kind === 'snooze') {
    fields = (
      <Field label={t('followUps.until')} id={`${formId}-until`}>
        <input {...NO_AUTOFILL}
          id={`${formId}-until`}
          type="date"
          required
          min={addDays(today, 1)}
          max={addDays(today, 365)}
          value={until}
          onChange={(e) => setUntil(e.target.value)}
        />
      </Field>
    );
  } else {
    fields = (
      <>
        <Field label={t('followUps.reasonCode')} id={`${formId}-code`}>
          <select {...NO_AUTOFILL} id={`${formId}-code`} value={dismissReason} onChange={(e) => setDismissReason(e.target.value)}>
            {DISMISS_REASONS.map((r) => (
              <option key={r} value={r}>
                {t(`followUps.dismissReason.${r}` as MessageKey)}
              </option>
            ))}
          </select>
        </Field>
        <Field label={t('followUps.reasonText')} id={`${formId}-reason`}>
          <input {...NO_AUTOFILL} id={`${formId}-reason`} type="text" value={reasonText} onChange={(e) => setReasonText(e.target.value)} />
        </Field>
      </>
    );
  }

  return (
    <Dialog.Root open onOpenChange={(isOpen) => !isOpen && onClose()}>
      <Dialog.Portal>
        <Dialog.Overlay className="overlay" />
        <Dialog.Content className="dialog" onCloseAutoFocus={returnFocus} aria-describedby={undefined}>
          <Dialog.Title className="dialog-title">{title}</Dialog.Title>
          <p className="dialog-text">
            {row.targetName}: {row.reason}
          </p>
          <form onSubmit={(e) => void submit(e)}>
            {fields}
            {held !== null &&
              (() => {
                const changed = planKey() !== held.key;
                return (
                  <ApprovalNotice
                    approvalId={held.approvalId}
                    message={changed ? t('approval.earlierWaiting') : undefined}
                    details={held.earlier > 0 && !changed ? [t('approval.earlierToo')] : []}
                    focusKey={held.shown}
                  />
                );
              })()}
            <ErrorDisplay errors={errors} />
            <div className="dialog-actions">
              <button type="submit" className="button button-primary" disabled={busy || noContacts}>
                {title}
              </button>
              <button type="button" className="button" onClick={onClose}>
                {t('form.cancel')}
              </button>
            </div>
          </form>
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  );
}

function Field({ label, id, children }: { label: string; id: string; children: ReactNode }): React.JSX.Element {
  return (
    <div className="field">
      <label className="field-label" htmlFor={id}>
        {label}
      </label>
      {children}
    </div>
  );
}
