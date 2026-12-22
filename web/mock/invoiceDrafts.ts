// The mock's sales invoice drafts (docs/specs/sales-invoice-drafts.md, #350): sales.save-invoice-draft,
// sales.discard-invoice-draft, the draft check and closing of sales.post-invoice, the record sales-invoice-draft and the
// list sales.invoice-draft-list, with the server's codes and texts. Served once the generated contracts have them.
import { addDecimals, multiplyDecimals, roundDecimal } from '../src/format/decimal.ts';
import type { CommandResult, EventSummary, TypedError } from '../src/contracts/types.ts';

type Row = Record<string, unknown>;
type Change = { stream: string; type: string; before: Row | null; after: Row };

/** The part of the mock server's outcome a draft adds to. */
export interface DraftOutcome {
  result: CommandResult;
  apply?: () => void;
  changes?: Change[];
  events?: EventSummary[];
}

interface Draft {
  companyId: string;
  id: string;
  status: 'draft' | 'posted' | 'discarded';
  invoiceNo: string | null;
  savedOn: string;
  customerName: string;
  content: Row;
}

const CONTENT = ['customerId', 'postingDate', 'documentDate', 'supplyDate', 'dueDate', 'currency', 'reference', 'quoteId', 'issuedNo'] as const;
const LINE = ['description', 'quantity', 'unitPrice', 'productGroup', 'taxCategory', 'dimensions', 'shipmentNo', 'shipmentLineNo', 'supplyDate'] as const;

const text = (v: unknown) => (typeof v === 'string' ? v : typeof v === 'number' ? String(v) : '');
const orNull = (v: unknown) => (v === undefined || (typeof v === 'string' && v.trim() === '') ? null : v);
const streamOf = (id: string) => `sales.invoice-draft/${id}`;
const amountOf = (line: Row) => (line.quantity === null || line.unitPrice === null ? null : roundDecimal(multiplyDecimals(text(line.quantity), text(line.unitPrice)), 2));
const netOf = (content: Row) => (content.lines as Row[]).reduce((sum, line) => addDecimals(sum, amountOf(line) ?? '0'), '0.00');
const problem = (code: string, field: string, rule: string, message: string, args?: Record<string, string>): TypedError => ({ code, message, field, rule, suggestion: null, ...(args ? { args } : {}) });

export class InvoiceDraftsMock {
  private drafts: Draft[] = [];

  reset(): void {
    this.drafts = [];
  }

  rows(companyId: string): Row[] {
    return this.drafts
      .filter((d) => d.companyId === companyId && d.status === 'draft')
      .map((d) => ({
        id: d.id,
        customerId: d.content.customerId,
        customerName: d.customerName,
        savedOn: d.savedOn,
        postingDate: d.content.postingDate,
        reference: d.content.reference,
        currency: d.content.currency ?? 'EUR',
        net: netOf(d.content),
      }));
  }

  record(id: string, companyId: string, version: (stream: string) => number): { id: string; entity: string; stream: string; version: number; values: Row } | null {
    const draft = this.drafts.find((d) => d.companyId === companyId && d.id === id);
    if (!draft) return null;
    const { customerId, lines, ...content } = draft.content;
    return {
      id,
      entity: 'sales-invoice-draft',
      stream: streamOf(id),
      version: version(streamOf(id)),
      values: {
        id,
        status: draft.status,
        customer: { id: customerId, label: draft.customerName },
        savedOn: draft.savedOn,
        ...content,
        netCurrency: content.currency ?? 'EUR',
        lines: (lines as Row[]).map((line) => ({ ...line, amount: amountOf(line) })),
        net: netOf(draft.content),
        invoiceNo: draft.invoiceNo,
      },
    };
  }

  save(p: Row, companyId: string, simulate: boolean, today: string, version: (stream: string) => number, customerName: (id: string) => string | undefined): DraftOutcome {
    const commandId = text(p.commandId);
    const existing = this.find(p, companyId);
    const failed = this.check(p, existing, version);
    if (failed) return refused(commandId, failed);
    const name = customerName(text(p.customerId));
    if (name === undefined) return refused(commandId, problem('customer.not-found', 'customerId', 'customer-exists', 'The customer does not exist.'));

    const content: Row = Object.fromEntries(CONTENT.map((member) => [member, orNull(p[member])]));
    content.lines = (Array.isArray(p.lines) ? (p.lines as Row[]) : []).map((line) => Object.fromEntries(LINE.map((member) => [member, orNull(line[member])])));
    // A partial slot: a key left out keeps the stored value, null clears it.
    const custom = Object.fromEntries(Object.entries({ ...((existing?.content.custom as Row | null) ?? {}), ...((p.custom as Row | null) ?? {}) }).filter(([, v]) => v !== null));
    content.custom = Object.keys(custom).length > 0 ? custom : null;
    if (existing && JSON.stringify(existing.content) === JSON.stringify(content)) return done(commandId, simulate, []);

    const draft: Draft = { companyId, id: existing?.id ?? commandId, status: 'draft', invoiceNo: null, savedOn: today, customerName: name, content };
    const event: EventSummary = { type: 'sales.invoice-draft-saved', stream: streamOf(draft.id), data: { draftId: draft.id, customerName: name, savedOn: today, ...content, net: netOf(content), netCurrency: content.currency ?? 'EUR' } };
    return {
      ...done(commandId, simulate, [event]),
      changes: [{ stream: event.stream!, type: event.type, before: existing ? { ...existing.content, status: 'draft' } : null, after: { ...content, status: 'draft' } }],
      apply: () => {
        if (existing) Object.assign(existing, draft);
        else this.drafts.push(draft);
      },
    };
  }

  discard(p: Row, companyId: string, simulate: boolean, version: (stream: string) => number): DraftOutcome {
    const commandId = text(p.commandId);
    const draft = this.find(p, companyId);
    const failed = this.check(p, draft, version);
    if (failed) return refused(commandId, failed);
    const event: EventSummary = { type: 'sales.invoice-draft-discarded', stream: streamOf(draft!.id), data: { draftId: draft!.id } };
    return { ...done(commandId, simulate, [event]), ...this.close(draft!, event, 'discarded', null) };
  }

  /** Posting: the draft check first, then the posting's own outcome, with the closing event when it is accepted. */
  post<T extends DraftOutcome>(p: Row, companyId: string, version: (stream: string) => number, posting: () => T): T | DraftOutcome {
    if (!text(p.draftId)) return posting();
    const draft = this.find(p, companyId);
    const failed = this.check(p, draft, version);
    if (failed) return refused(text(p.commandId), failed);
    const outcome = posting();
    if (outcome.result.status === 'refused') return outcome;
    const invoiceNo = outcome.result.numbers[0]?.number ?? '';
    const event: EventSummary = { type: 'sales.invoice-draft-posted', stream: streamOf(draft!.id), data: { draftId: draft!.id, invoiceNo } };
    const closing = this.close(draft!, event, 'posted', invoiceNo);
    return {
      ...outcome,
      result: { ...outcome.result, events: [...outcome.result.events, event] },
      events: [...(outcome.events ?? []), event],
      changes: [...(outcome.changes ?? []), ...closing.changes],
      apply: () => {
        outcome.apply?.();
        closing.apply();
      },
    };
  }

  private find(p: Row, companyId: string): Draft | undefined {
    return text(p.draftId) ? this.drafts.find((d) => d.companyId === companyId && d.id === text(p.draftId)) : undefined;
  }

  private check(p: Row, draft: Draft | undefined, version: (stream: string) => number): TypedError | null {
    if (!text(p.draftId)) return null;
    if (!draft) return problem('sales.invoice-draft-not-found', 'draftId', 'draft-exists', 'The invoice draft does not exist.');
    if (draft.status !== 'draft') {
      const posted = draft.invoiceNo ? `: it was posted as ${draft.invoiceNo}` : '';
      return problem('sales.invoice-draft-closed', 'draftId', 'draft-open', `The draft is closed${posted}.`, { status: draft.status, ...(draft.invoiceNo ? { invoiceNo: draft.invoiceNo } : {}) });
    }
    if (!text(p.draftVersion)) return problem('sales.invoice-draft-version-required', 'draftVersion', 'draft-version-given', 'Name the version of the draft you worked on.');
    const current = version(streamOf(draft.id));
    return Number(text(p.draftVersion)) === current
      ? null
      : problem('sales.invoice-draft-version-conflict', 'draftVersion', 'draft-version-current', `The draft is at version ${current}; reload it and try again.`, { version: String(current) });
  }

  private close(draft: Draft, event: EventSummary, status: 'posted' | 'discarded', invoiceNo: string | null) {
    return {
      changes: [{ stream: event.stream!, type: event.type, before: { status: 'draft' } as Row, after: { status, invoiceNo } as Row }],
      apply: () => {
        draft.status = status;
        draft.invoiceNo = invoiceNo;
      },
    };
  }
}

function done(commandId: string, simulate: boolean, events: EventSummary[]): DraftOutcome {
  return { result: { status: simulate ? 'simulated' : 'committed', commandId, events, journalLines: [], numbers: [], errors: [], warnings: [] }, events };
}

function refused(commandId: string, error: TypedError): DraftOutcome {
  return { result: { status: 'refused', commandId, events: [], journalLines: [], numbers: [], errors: [error], warnings: [] } };
}
