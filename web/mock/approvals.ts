// The approval card's answers of the mock (docs/specs/approval-review-card.md, A1 and A2; #116), in the server's wire form: a
// request as GET /approvals/{approvalId} reads it, and what each command of a plan did or would do. The mock keeps amounts
// as text; here they are numbers where the contract says so, as the server writes them.

import type { Approval } from '../src/api/approvals.ts';
import type { ActorRef, ContractSchema, EventSummary, JournalLine, TypedError } from '../src/contracts/types.ts';
import { SERVER_METADATA } from './data.ts';

interface Contract {
  name: string;
  labels?: { en: string; et: string };
  schema?: ContractSchema;
}

const contracts = (list: unknown[]) => new Map((list as Contract[]).map((contract) => [contract.name, contract]));
const COMMANDS = contracts(SERVER_METADATA.commands);
const EVENTS = contracts(SERVER_METADATA.events);

/** A command that waits for a person, with who asked for it and why. */
export interface Waiting {
  approvalId: string;
  asker: ActorRef;
  /** The person an agent acts for. */
  onBehalfOf: ActorRef | null;
  openedAt: string;
  rule: string;
  status: 'pending' | 'approved' | 'rejected';
  steps: { command: string; payload: Record<string, unknown> }[];
  decidedBy: ActorRef | null;
  /** The rejection's reason code. */
  reason: string | null;
  note: string | null;
}

/** A request is one's own when one asked for it, or one's agent did: then another person approves it (decision 11). */
export const isOwn = ({ asker, onBehalfOf }: Waiting, person: string): boolean => asker.id === person || onBehalfOf?.id === person;

const labelsOf = (command: string) => COMMANDS.get(command)?.labels ?? { en: command, et: command };

/** What a request is called: its first command's label, and how many more there are. */
export function titleOf(steps: Waiting['steps']): { en: string; et: string } {
  const { en, et } = labelsOf(steps[0]?.command ?? '');
  const more = steps.length - 1;
  return more > 0 ? { en: `${en} + ${more} more`, et: `${et} + veel ${more}` } : { en, et };
}

/** Values with numbers where the schema has numbers. */
function typed(value: unknown, schema: ContractSchema | undefined): unknown {
  if (Array.isArray(value)) return value.map((item) => typed(item, schema?.items));
  if (typeof value === 'object' && value !== null) return Object.fromEntries(Object.entries(value).map(([name, member]) => [name, typed(member, schema?.properties?.[name])]));
  const types = [schema?.type].flat();
  return typeof value === 'string' && value !== '' && (types.includes('number') || types.includes('integer')) ? Number(value) : value;
}

/**
 * A command as it is stored: every member of its contract, null where nothing was sent; one that a null clears is there only
 * when it was sent. The reason stands beside it.
 */
function storedInput(command: string, { provenance: _beside, ...payload }: Record<string, unknown>): unknown {
  const schema = COMMANDS.get(command)?.schema;
  const members = Object.entries(schema?.properties ?? {}).filter(([name, member]) => name !== 'provenance' && !member['x-null-clears']);
  return typed({ ...Object.fromEntries(members.map(([name]) => [name, null])), ...payload }, schema);
}

/** The answer of GET /approvals/{approvalId} to `person`. */
export function approvalAnswer(held: Waiting, person: string): Approval {
  const provenance = held.steps[0]?.payload.provenance as { reason?: string; sources?: Approval['sources'] } | undefined;
  return {
    id: held.approvalId,
    status: held.status,
    labels: titleOf(held.steps),
    openedAt: held.openedAt,
    requestedBy: held.asker,
    onBehalfOf: held.onBehalfOf,
    own: isOwn(held, person),
    steps: held.steps.map(({ command, payload }) => ({
      command,
      commandId: String(payload.commandId),
      labels: labelsOf(command),
      partnerModule: null,
      input: storedInput(command, payload),
      withheld: false,
      withheldReason: null,
      redacted: null,
    })),
    followUps: [],
    policy: { rule: held.rule, policyVersion: 1, consequenceClass: false, followUp: null },
    reason: provenance?.reason ?? null,
    sources: (provenance?.sources ?? []).map(({ kind, id, label }) => ({ kind, id, label: label ?? null })),
    vouched: false,
    decidedBy: held.decidedBy,
    rejectionReason: held.reason as Approval['rejectionReason'],
    note: held.note,
  };
}

/** What a command did or would do, before it is written as an answer. */
export interface Done {
  result: { commandId: string; events: readonly EventSummary[]; journalLines: readonly JournalLine[]; numbers: readonly { series: string; number: string }[]; warnings: readonly TypedError[] };
  entries?: readonly { postingDate: string; documentNo: string; description: string | null; lines: readonly { account: string; accountName: string | null; amount: string; currency: string; description: string }[] }[];
}

/** One command of a plan's answer, as the server writes it. */
export interface StepAnswer {
  command: string;
  commandId: string;
  succeeded: boolean;
  events: { stream: string | undefined; type: string; data: unknown }[];
  records: { record: string | undefined; version: number; data: unknown }[];
  journalEntries: { postingDate?: string; documentNo?: string; description?: string | null; currency?: string; lines: unknown[] }[];
  numbers: { series: string; sequence: number; value: string }[];
  warnings: readonly TypedError[];
  errors: TypedError[];
}

/** `version` says which version a saved record gets. */
export function stepAnswer(command: string, { result, entries }: Done, version: (stream: string) => number = () => 1): StepAnswer {
  const saved = result.events.filter((e) => e.type === 'record.saved');
  return {
    command,
    commandId: result.commandId,
    succeeded: true,
    events: result.events.filter((e) => e.type !== 'record.saved').map(({ stream, type, data }) => ({ stream, type, data: typed(data, EVENTS.get(type)?.schema) })),
    records: saved.map(({ stream, data }) => ({ record: stream, version: version(stream ?? ''), data })),
    journalEntries: entries
      ? entries.map(({ postingDate, documentNo, description, lines }) => ({
          postingDate,
          documentNo,
          description,
          currency: lines[0]?.currency ?? 'EUR',
          lines: lines.map(({ account, accountName, amount, description: text }) => ({ account, amount: Number(amount), dimensions: {}, description: text, accountName })),
        }))
      : result.journalLines.length > 0
        ? [{ lines: [...result.journalLines] }]
        : [],
    numbers: result.numbers.map(({ series, number }) => ({ series, sequence: Number(/\d+$/.exec(number)?.[0] ?? 1), value: number })),
    warnings: result.warnings,
    errors: [],
  };
}

/** The approval's own step, the first of its answer (RVA20). */
export const approvedStep = (commandId: string, companyId: string, approvalId: string): StepAnswer => ({
  command: 'approval.approve',
  commandId,
  succeeded: true,
  events: [{ stream: `approval/${companyId}:${approvalId}`, type: 'approval.approved', data: { approvalId } }],
  records: [],
  journalEntries: [],
  numbers: [],
  warnings: [],
  errors: [],
});
