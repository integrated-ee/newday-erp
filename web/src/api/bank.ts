import type { TypedError } from '../contracts/types';
import { adaptError } from './adapt';

// Spec docs/specs/bank-web.md §6 (BW60-BW69, #370): the statement upload with a preview. HttpApiClient implements the
// client; the adapter keeps every amount as the exact decimal text the server sent.

/** What a statement line of a simulated upload would get proposed (the server's `BankEntryProposal`). */
export interface StatementUploadProposal {
  kind: string;
  rule: string;
  /** `{ kind, id }` of the proposed customer or vendor, or null for a link. */
  party: { kind: string; id: string } | null;
  paymentNo: string | null;
  applications: { documentNo: string; amount: string | null }[];
  /** The bound rule provider that proposed it; null for the built-in rule (docs/specs/bank-entry-rules.md). */
  provider?: string | null;
}

/** One entry a simulated upload would import. Amounts are exact decimal text, as the server sent them. */
export interface StatementUploadLine {
  line: number;
  bookingDate: string;
  amount: string;
  bankReference: string | null;
  counterpartyName: string | null;
  reference: string | null;
  remittanceText: string | null;
  duplicateOf: string | null;
  proposal: StatementUploadProposal | null;
  proposalPartyName: string | null;
  /**
   * Who would propose it (docs/specs/bank-entry-rules.md, BER16): "Built-in rule", the bound provider's title, or
   * "External: {source}"; null without a proposal. The web translates the fixed texts (`ProposedByText`).
   */
  proposedBy?: string | null;
}

/** What a statement of a simulated upload would import. */
export interface StatementUploadPreview {
  fromDate: string;
  toDate: string;
  currency: string;
  openingBalance: string;
  closingBalance: string;
  lines: StatementUploadLine[];
}

/** One statement of an uploaded file and what became (or would become) of it. */
export interface StatementUploadResult {
  statementId: string;
  iban: string;
  bankAccount: string | null;
  commandId: string | null;
  committed: boolean;
  errors: TypedError[];
  contentHash: string;
  /** On a simulated upload, when the statement would import; null otherwise. */
  preview: StatementUploadPreview | null;
}

/** What `POST /bank/statements` answers. */
export interface StatementUpload {
  contentHash: string;
  format: string;
  /** True for `?simulate=true`: nothing was written. */
  simulated: boolean;
  statements: StatementUploadResult[];
}

/** A refused upload (400 `bank-file.unreadable`, 403, …): the status and the server's typed errors. */
export class StatementUploadError extends Error {
  constructor(
    message: string,
    readonly status: number,
    readonly errors: TypedError[],
  ) {
    super(message);
    this.name = 'StatementUploadError';
  }
}

/** What the upload page asks the server. `HttpApiClient` implements it next to `ApiClient`. */
export interface BankClient {
  /**
   * POST /bank/statements (`?simulate=true` when `options.simulate`), multipart field `file`, with the token and the
   * company header. A refusal (4xx with typed errors) rejects with `StatementUploadError`.
   */
  uploadBankStatement(file: Blob, fileName: string, companyId: string, options: { simulate: boolean }): Promise<StatementUpload>;
}

/** True when the client also uploads bank statements. */
export function isBankClient(client: unknown): client is BankClient {
  return typeof (client as Partial<BankClient> | null)?.uploadBankStatement === 'function';
}

/** The upload response as the web app uses it: decimals stay exact text (the JSON is read with `parseJsonExact`). */
export function adaptStatementUpload(json: unknown): StatementUpload {
  const raw = record(json);
  return {
    contentHash: text(raw.contentHash) ?? '',
    format: text(raw.format) ?? '',
    simulated: raw.simulated === true || raw.simulated === 'true',
    statements: list(raw.statements).map(adaptResult),
  };
}

type Json = Record<string, unknown>;

const record = (v: unknown): Json => (typeof v === 'object' && v !== null && !Array.isArray(v) ? (v as Json) : {});
const list = (v: unknown): unknown[] => (Array.isArray(v) ? v : []);
const text = (v: unknown): string | null => (typeof v === 'string' ? v : null);
/** A decimal as exact text: the literal the server sent (parseJsonExact), or a number's own text. */
const decimal = (v: unknown): string => (typeof v === 'string' ? v : typeof v === 'number' ? String(v) : '0');
const decimalOrNull = (v: unknown): string | null => (v === null || v === undefined ? null : decimal(v));
const whole = (v: unknown): number => (typeof v === 'number' ? v : typeof v === 'string' && v.trim() !== '' ? Number(v) : 0);

function adaptResult(raw: unknown): StatementUploadResult {
  const r = record(raw);
  return {
    statementId: text(r.statementId) ?? '',
    iban: text(r.iban) ?? '',
    bankAccount: text(r.bankAccount),
    commandId: text(r.commandId),
    committed: r.committed === true || r.committed === 'true',
    errors: list(r.errors).map(adaptError).filter((e): e is TypedError => e !== null),
    contentHash: text(r.contentHash) ?? '',
    preview: r.preview === null || r.preview === undefined ? null : adaptPreview(r.preview),
  };
}

function adaptPreview(raw: unknown): StatementUploadPreview {
  const p = record(raw);
  return {
    fromDate: text(p.fromDate) ?? '',
    toDate: text(p.toDate) ?? '',
    currency: text(p.currency) ?? '',
    openingBalance: decimal(p.openingBalance),
    closingBalance: decimal(p.closingBalance),
    lines: list(p.lines).map((line) => {
      const l = record(line);
      return {
        line: whole(l.line),
        bookingDate: text(l.bookingDate) ?? '',
        amount: decimal(l.amount),
        bankReference: text(l.bankReference),
        counterpartyName: text(l.counterpartyName),
        reference: text(l.reference),
        remittanceText: text(l.remittanceText),
        duplicateOf: text(l.duplicateOf),
        proposal: l.proposal === null || l.proposal === undefined ? null : adaptProposal(l.proposal),
        proposalPartyName: text(l.proposalPartyName),
        proposedBy: text(l.proposedBy),
      };
    }),
  };
}

function adaptProposal(raw: unknown): StatementUploadProposal {
  const p = record(raw);
  const party = p.party === null || p.party === undefined ? null : record(p.party);
  return {
    kind: text(p.kind) ?? '',
    rule: text(p.rule) ?? '',
    party: party === null ? null : { kind: text(party.kind) ?? '', id: text(party.id) ?? '' },
    paymentNo: text(p.paymentNo),
    provider: text(p.provider),
    applications: list(p.applications).map((a) => {
      const app = record(a);
      return { documentNo: text(app.documentNo) ?? '', amount: decimalOrNull(app.amount) };
    }),
  };
}
