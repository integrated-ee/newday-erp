// The planning mock (spec planning MRP87, #492): canned answers of the server's wire shape, not a planner. MRP51's
// requirement rows and proposals for DOOR at PLANT on 7 Dec 2026, the set PLN-1 saved from them, and the commands that
// save, accept and discard sets. Accepting creates the production follow-ups as draft orders in the production mock,
// with the numbers its simulation previewed (MRP73).
import type { CommandResult, EventSummary, TypedError } from "../src/contracts/types.ts";
import type { ProductionMock } from "./production.ts";

type Payload = Record<string, unknown>;
type Row = Record<string, unknown>;

export interface PlanningOutcome {
  result: CommandResult;
  apply?: () => void;
  events?: EventSummary[];
}

/** The basis of MRP51's read: one fingerprint for every row of it. */
const BASIS = "5f0c7b0e3a9d4c1b8e2f6a7d9c0b1e2f3a4b5c6d7e8f90a1b2c3d4e5f6a7b8c9";
const AS_OF = "2026-12-07";
const HORIZON = 90;
const PLANT = "PLANT";
/** The seeded set PLN-1 (MRP87). */
export const PLN1_SET_ID = "5e7a1c00-0000-4000-8000-000000000001";

const header = { locationCode: PLANT, asOf: AS_OF, horizonDays: HORIZON, basis: BASIS };

/** MRP51's six requirement rows (DOOR, BLANK, COIL-1000, COIL-2000 at PLANT), as planning.requirements answers them. */
function requirementRows(asOf = AS_OF): Row[] {
  const row = (
    itemNo: string,
    level: number,
    kind: string,
    document: string,
    date: string,
    status: string,
    [quantity, reserved, stock, incoming, proposed, uncovered]: number[],
  ): Row => ({
    id: `${itemNo}:${document}`,
    itemNo,
    level,
    kind,
    document,
    date,
    pastDue: false,
    quantity,
    reserved,
    stock,
    incoming,
    proposed,
    uncovered,
    status,
    coverage: [],
    ...header,
    asOf,
  });
  return [
    row("DOOR", 0, "sales-line", "SO-1/1", "2026-12-14", "proposed", [10, 0, 2, 4, 4, 0]),
    row("BLANK", 1, "production-component", "MO-1/1", "2026-12-09", "proposed", [4, 1, 0, 2, 1, 0]),
    row("BLANK", 1, "planned-component", "P-1/1", "2026-12-12", "proposed", [4, 0, 0, 0, 4, 0]),
    row("COIL-1000", 2, "production-component", "MO-2/1", "2026-12-08", "covered", [6, 6, 0, 0, 0, 0]),
    row("COIL-1000", 2, "planned-component", "P-2/1", "2026-12-08", "covered", [6, 0, 6, 0, 0, 0]),
    row("COIL-2000", 2, "planned-component", "P-3/1", "2026-12-11", "covered", [6, 0, 6, 0, 0, 0]),
  ];
}

const cut = (lot: string, cls: string, batches: number, lengthUsed: number, lengthLeft: number, endPiece: boolean | null): Row => ({
  source: lot,
  class: cls,
  lot,
  orderNo: null,
  lineNo: null,
  proposalId: null,
  batches,
  lengthUsed,
  lengthLeft,
  endPiece,
  inputArea: 6,
  itemArea: 6,
  otherArea: 0,
  scrapArea: 0,
  yieldPercent: 100,
  scrapPercent: 0,
});

/** MRP51's proposals P-1, P-2 and P-3, as planning.proposals answers them. */
function proposalRows(asOf = AS_OF): Row[] {
  const production = (
    id: string,
    itemNo: string,
    alternative: string,
    startDate: string,
    dueDate: string,
    quantity: number,
    batches: number | null,
    excess: number,
    cuts: Row[],
    costs: [number, number, number],
  ): Row => ({
    id,
    kind: "production",
    itemNo,
    alternative,
    vendorId: null,
    vendorName: null,
    currency: null,
    unitPrice: null,
    quantity,
    batches,
    excess,
    startDate,
    orderDate: null,
    dueDate,
    late: false,
    pegging: [],
    excessPieces: [],
    cuts,
    materialCost: costs[0],
    byProductValue: 0,
    operationCost: costs[1],
    totalCost: costs[0] + costs[1],
    costPerUnit: costs[2],
    ...header,
    asOf,
  });
  return [
    production("P-1", "DOOR", "1", "2026-12-12", "2026-12-14", 4, null, 0, [], [0, 0, 0]),
    production("P-2", "BLANK", "B", "2026-12-08", "2026-12-09", 2, 2, 0, [cut("K-23", "remnant", 2, 6, 1, true)], [96, 6, 51]),
    production("P-3", "BLANK", "A", "2026-12-11", "2026-12-12", 4, 2, 1, [cut("K-21", "opened", 2, 6, 27, null)], [192, 6, 49.5]),
  ];
}

interface SavedProposal {
  payload: Row;
  status: "saved" | "accepted" | "declined";
}

interface ProposalSet {
  companyId: string;
  setId: string;
  no: string;
  status: "saved" | "accepted" | "discarded";
  origin: "plan" | "external";
  source: string | null;
  externalRef: string | null;
  savedBy: string;
  asOf: string;
  locationCode: string;
  scope: Row | null;
  note: string | null;
  basis: string | null;
  acceptanceVersion: number;
  proposals: SavedProposal[];
  createdOrders: { commandId: string; kind: string; proposalIds: string[]; orderNo: string | null }[];
}

/** The proposals of a save as the command takes them: MRP51's rows mapped the way the web's Save proposals maps them. */
function savedFrom(rows: Row[]): Row[] {
  return rows.map((p) => ({
    id: p.id,
    kind: p.kind,
    itemNo: p.itemNo,
    dueDate: p.dueDate,
    startDate: p.startDate,
    bomAlternative: p.alternative,
    ...(p.batches !== null ? { batches: p.batches } : { quantity: p.quantity }),
    ...((p.cuts as Row[]).length > 0 ? { cuts: (p.cuts as Row[]).map((c) => ({ batches: c.batches, lot: c.lot })) } : {}),
  }));
}

function seedSets(): ProposalSet[] {
  return [
    {
      companyId: "demo",
      setId: PLN1_SET_ID,
      no: "PLN-1",
      status: "saved",
      origin: "plan",
      source: null,
      externalRef: null,
      savedBy: "planner@dev",
      asOf: AS_OF,
      locationCode: PLANT,
      scope: { itemNo: ["DOOR"], horizonDays: HORIZON },
      note: null,
      basis: BASIS,
      acceptanceVersion: 0,
      proposals: savedFrom(proposalRows()).map((payload) => ({ payload, status: "saved" })),
      createdOrders: [],
    },
  ];
}

const text = (value: unknown): string => (typeof value === "string" ? value : typeof value === "number" ? String(value) : "");
const error = (code: string, message: string, field: string | null, rule: string): TypedError => ({ code, message, field, rule, suggestion: null });
const setStream = (companyId: string, setId: string) => `planning-proposal-set/${companyId}:${setId}`;

/** A follow-up's command id, derived from the set and the proposal as DerivedIds derives it on the server (a stand-in). */
function derivedId(setId: string, proposalId: string): string {
  let hash = 0;
  for (const ch of `${setId}/production/${proposalId}`) hash = (hash * 31 + ch.charCodeAt(0)) >>> 0;
  const hex = hash.toString(16).padStart(8, "0");
  return `${hex}-0000-4000-8000-${proposalId.replace(/\D/g, "").padStart(12, "0")}`;
}

function refused(commandId: string, errors: TypedError[]): PlanningOutcome {
  return { result: { status: "refused", commandId, events: [], journalLines: [], numbers: [], errors, warnings: [] } };
}

const ok = (simulate: boolean, commandId: string, events: EventSummary[], numbers: CommandResult["numbers"]): CommandResult => ({
  status: simulate ? "simulated" : "committed",
  commandId,
  events,
  journalLines: [],
  numbers,
  errors: [],
  warnings: [],
});

export class PlanningMock {
  private sets = seedSets();

  constructor(private readonly production: ProductionMock) {}

  reset(): void {
    this.sets = seedSets();
  }

  /** The rows of a planning query, or null when the query is not planning's; the plan's own filters are taken here. */
  rows(query: string, companyId: string, params: URLSearchParams): { rows: Row[]; params: URLSearchParams } | null {
    const rest = new URLSearchParams(params);
    const take = (name: string) => {
      const value = rest.get(name);
      rest.delete(name);
      return value;
    };
    switch (query) {
      case "planning.requirements":
      case "planning.proposals": {
        const items = (take("itemNo") ?? "").split(",").filter((i) => i !== "");
        const location = take("locationCode");
        const asOf = take("asOf") || AS_OF;
        take("horizonDays");
        // MRP51 is DOOR's plan at PLANT: its scope takes in BLANK and the coils too.
        const planned = location === PLANT && items.some((i) => ["DOOR", "BLANK", "COIL-1000", "COIL-2000"].includes(i));
        if (!planned) return { rows: [], params: rest };
        return { rows: query === "planning.requirements" ? requirementRows(asOf) : proposalRows(asOf), params: rest };
      }
      case "planning.proposal-set-list":
        return {
          rows: this.sets
            .filter((s) => s.companyId === companyId)
            .map((s) => ({ id: s.setId, setId: s.setId, no: s.no, status: s.status, locationCode: s.locationCode, origin: s.origin, asOf: s.asOf, source: s.source })),
          params: rest,
        };
      case "planning.item-parameter-list":
      case "planning.sourcing-list":
      case "planning.cut-pattern-list":
        return { rows: [], params: rest };
      default:
        return null;
    }
  }

  /** The record planning-proposal-set, null when there is no such set, undefined when the entity is not planning's. */
  record(entity: string, id: string, companyId: string): { id: string; entity: string; stream: string; version: number; values: Row } | null | undefined {
    if (entity !== "planning-proposal-set") return undefined;
    const set = this.sets.find((s) => s.companyId === companyId && s.setId === id);
    if (!set) return null;
    const version = 1 + (set.status === "saved" ? 0 : 1);
    return {
      id: set.setId,
      entity,
      stream: setStream(companyId, set.setId),
      version,
      values: {
        setId: set.setId,
        no: set.no,
        status: set.status,
        origin: set.origin,
        source: set.source,
        externalRef: set.externalRef,
        savedBy: set.savedBy,
        asOf: set.asOf,
        locationCode: set.locationCode,
        scope: set.scope ? `${((set.scope.itemNo as string[] | undefined) ?? []).join(", ")}, ${text(set.scope.horizonDays)} days` : null,
        note: set.note,
        basis: set.basis,
        acceptanceVersion: set.acceptanceVersion,
        proposals: set.proposals.map(({ payload: p, status }) => ({
          id: p.id,
          status,
          kind: p.kind,
          itemNo: p.itemNo,
          bomAlternative: p.bomAlternative ?? null,
          vendorId: p.vendorId ?? null,
          currency: p.currency ?? null,
          unitPrice: p.unitPrice ?? null,
          quantity: p.quantity ?? p.batches ?? null,
          batches: p.batches ?? null,
          startDate: p.startDate ?? null,
          orderDate: p.orderDate ?? null,
          dueDate: p.dueDate,
          cuts: ((p.cuts as Row[] | undefined) ?? []).map((c) => ({ source: c.lot ?? c.purchaseProposal ?? "", lot: c.lot ?? null, batches: c.batches })),
          materialCost: null,
          byProductValue: null,
          operationCost: null,
          totalCost: null,
          costPerUnit: null,
        })),
        createdOrders: set.createdOrders.map((o) => ({ ...o, beingRecorded: false })),
        warnings: [],
        proposalIds: set.proposals.map((p) => p.payload.id),
      },
    };
  }

  /** A planning command, or null when the command is not planning's. */
  run(name: string, p: Payload, companyId: string, simulate: boolean): PlanningOutcome | null {
    const commandId = text(p.commandId);
    switch (name) {
      case "planning.save-proposals":
        return this.save(p, companyId, simulate, commandId);
      case "planning.accept-proposals":
        return this.withOpenSet(p, companyId, commandId, (set) => this.accept(set, p, companyId, simulate, commandId));
      case "planning.discard-proposals":
        return this.withOpenSet(p, companyId, commandId, (set) => {
          const event: EventSummary = { type: "planning.proposals-discarded", stream: setStream(companyId, set.setId), data: { setId: set.setId, reason: text(p.reason) || null } };
          return {
            result: ok(simulate, commandId, [event], []),
            events: [event],
            apply: () => {
              set.status = "discarded";
            },
          };
        });
      default:
        return null;
    }
  }

  private save(p: Payload, companyId: string, simulate: boolean, commandId: string): PlanningOutcome {
    // price-rules decision 14 (#549): a purchase proposal sent without a unit price gets its sourcing price at save and is
    // marked priceDefaulted; the mock has no sourcing, so it marks the proposal and leaves the price empty.
    const proposals = (Array.isArray(p.proposals) ? (p.proposals as Row[]) : []).map((proposal) =>
      proposal.kind === "purchase" && (proposal.unitPrice === undefined || proposal.unitPrice === null || proposal.unitPrice === "")
        ? { ...proposal, priceDefaulted: true }
        : proposal,
    );
    const setId = text(p.setId) || commandId;
    const errors: TypedError[] = [];
    if (!text(p.locationCode)) errors.push(error("location.not-found", "Enter the location.", "locationCode", "location-exists"));
    if (proposals.length === 0) errors.push(error("planning.proposals-required", "Save at least one proposal.", "proposals", "proposals-required"));
    if (this.sets.some((s) => s.companyId === companyId && s.setId === setId)) {
      errors.push(error("planning.set-exists", `There is already a proposal set ${setId}.`, "setId", "set-new"));
    }
    if (errors.length > 0) return refused(commandId, errors);
    const drawn = this.sets.filter((s) => s.companyId === companyId).map((s) => Number(s.no.slice(4)));
    const no = `PLN-${Math.max(0, ...drawn) + 1}`;
    const scope = typeof p.scope === "object" && p.scope !== null ? (p.scope as Row) : null;
    const set: ProposalSet = {
      companyId,
      setId,
      no,
      status: "saved",
      origin: scope ? "plan" : "external",
      source: text(p.source) || null,
      externalRef: text(p.externalRef) || null,
      savedBy: "admin@dev",
      asOf: text(p.asOf),
      locationCode: text(p.locationCode),
      scope,
      note: text(p.note) || null,
      basis: text(p.basis) || null,
      acceptanceVersion: 0,
      proposals: proposals.map((payload) => ({ payload, status: "saved" })),
      createdOrders: [],
    };
    const event: EventSummary = {
      type: "planning.proposals-saved",
      stream: setStream(companyId, setId),
      data: { setId, no, locationCode: set.locationCode, asOf: set.asOf, scope, basis: set.basis, acceptanceVersion: 0, proposals, note: set.note, source: set.source, externalRef: set.externalRef },
    };
    return {
      result: ok(simulate, commandId, [event], [{ series: "PLN", number: no, preview: simulate }]),
      events: [event],
      apply: () => {
        this.sets.push(set);
      },
    };
  }

  private withOpenSet(p: Payload, companyId: string, commandId: string, then: (set: ProposalSet) => PlanningOutcome): PlanningOutcome {
    const setId = text(p.setId);
    const set = this.sets.find((s) => s.companyId === companyId && s.setId === setId);
    if (!set) return refused(commandId, [error("planning.set-not-found", `There is no proposal set ${setId}.`, "setId", "set-exists")]);
    if (set.status !== "saved") return refused(commandId, [error("planning.set-not-open", `The proposal set ${set.no} is ${set.status}.`, "setId", "set-open")]);
    return then(set);
  }

  private accept(set: ProposalSet, p: Payload, companyId: string, simulate: boolean, commandId: string): PlanningOutcome {
    const ids = Array.isArray(p.proposalIds) ? (p.proposalIds as unknown[]).map(text) : [];
    const unknown = ids.findIndex((id) => !set.proposals.some((s) => s.payload.id === id));
    if (unknown >= 0) return refused(commandId, [error("planning.proposal-not-found", `The set has no proposal ${ids[unknown]}.`, `proposalIds[${unknown}]`, "proposal-exists")]);
    // Production follow-ups in proposal order; the mock's sets carry no purchases.
    const accepted = set.proposals.filter((s) => ids.includes(text(s.payload.id)) && s.payload.kind === "production");
    const followUps = accepted.map((s) => ({ commandId: derivedId(set.setId, text(s.payload.id)), kind: "production", proposalIds: [text(s.payload.id)] }));
    const drafts = this.production.draftOrders(
      companyId,
      accepted.map((s) => ({
        itemNo: text(s.payload.itemNo),
        locationCode: set.locationCode,
        quantity: text(s.payload.quantity ?? s.payload.batches) || "0",
        startDate: text(s.payload.startDate),
        dueDate: text(s.payload.dueDate) || null,
        sourceRef: `${set.no}/${text(s.payload.id)}`,
      })),
    );
    const declined = set.proposals.map((s) => text(s.payload.id)).filter((id) => !ids.includes(id));
    const events: EventSummary[] = [
      { type: "planning.proposals-accepted", stream: setStream(companyId, set.setId), data: { setId: set.setId, proposalIds: ids, declined, followUps } },
      { type: "planning.acceptance-recorded", stream: `planning-acceptance/${companyId}:${set.locationCode}`, data: { setId: set.setId, no: set.no } },
      ...drafts.events,
    ];
    return {
      result: ok(simulate, commandId, events, drafts.numbers.map((number) => ({ series: "MO", number, preview: simulate }))),
      events,
      apply: () => {
        drafts.apply();
        set.status = "accepted";
        for (const s of set.proposals) s.status = ids.includes(text(s.payload.id)) ? "accepted" : "declined";
        set.createdOrders = followUps.map((f, i) => ({ ...f, orderNo: drafts.numbers[i] ?? null }));
      },
    };
  }
}
