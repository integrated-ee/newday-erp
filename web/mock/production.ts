// The production orders of the mock API (spec production-web PW126, the e2e tests PW130-PW135). Like the rest of the
// mock it is NOT the business logic (that is NewDay.Modules.Manufacturing): it keeps a few orders and postings with the
// read models' field names and answers the production commands with canned results of the same shape as the server's
// (events on the order's stream, the posting saved on its own stream, the journal lines, the numbers drawn), so the
// production pages can be tried without a server. Costs are simple: a unit cost per item, a rate per work center hour,
// a standard cost per unit for standard-cost output, else the order's remaining charged cost.

import {
  addDecimals,
  compareDecimals,
  multiplyDecimals,
  roundDecimal,
} from "../src/format/decimal.ts";
import type {
  CommandResult,
  EventSummary,
  JournalLine,
  TypedError,
} from "../src/contracts/types.ts";

type Payload = Record<string, unknown>;
type Row = Record<string, unknown>;

/** What a production command would write, in the shape handlers.ts commits (its Outcome). */
export interface ProductionOutcome {
  result: CommandResult;
  apply?: () => void;
  entries?: {
    postingDate: string;
    documentNo: string;
    description: string | null;
    lines: ProductionLedgerLine[];
  }[];
  events?: EventSummary[];
}

/** A ledger line as handlers.ts keeps it (signed amount, debit positive). */
export interface ProductionLedgerLine {
  account: string;
  accountName: string | null;
  amount: string;
  currency: string;
  description: string;
  party: null;
  facts: [];
}

interface Item {
  no: string;
  description: string;
  unit: string;
  productGroup: string;
  tracking: "none" | "lot" | "serial";
  costingMethod: "average" | "fifo" | "standard";
  /** The mock's unit cost of the item's stock. */
  unitCost: string;
  /** The standard cost per unit of a standard-cost output. */
  standard: string | null;
  methodChangedOn: string | null;
}

interface Component {
  lineNo: number;
  itemNo: string;
  locationCode: string;
  expected: string;
  consumed: string;
  reserved: string;
  value: string;
  /** The bound provider that reserved the line (its last production.material-reserved's rule); null or absent when none (#626). */
  rule?: string | null;
}

interface Operation {
  operationNo: number;
  workCenterCode: string;
  expectedHours: string;
  actualHours: string;
  crewSize: number;
}

interface Output {
  lineNo: number;
  itemNo: string;
  planned: string;
  output: string;
}

interface Order {
  companyId: string;
  no: string;
  itemNo: string;
  locationCode: string;
  quantity: string;
  startDate: string;
  dueDate: string | null;
  status: "draft" | "released" | "closed";
  components: Component[];
  operations: Operation[];
  outputs: Output[];
  charged: string;
  attributed: string;
  variances: { type: string; amount: string }[];
}

interface PostingLine {
  line: number;
  itemNo: string | null;
  orderLine: number;
  quantity: string;
  hours: string;
  lot: string | null;
  serials: string[];
  /** The unit consumed into: its lot or serial (as the server's posting record shows it). */
  forUnit: string | null;
  value: string;
}

interface Posting {
  companyId: string;
  no: string;
  orderNo: string;
  kind: "consumption" | "time" | "output";
  postingDate: string;
  reversedOn: string | null;
  lines: PostingLine[];
  value: string;
}

/** A work center's cost per hour (labour, machine and overhead together). */
const WORK_CENTER_RATES: Record<string, string> = {
  CNC: "100",
  ASSY: "32",
  FIT: "40",
};

/** Bills of material and routings per item and unit of output (the mock's certified V1). */
const BOMS: Record<string, { itemNo: string; per: string }[]> = {
  TABLE: [
    { itemNo: "BOARD", per: "4" },
    { itemNo: "SCREW", per: "16" },
    { itemNo: "RESIN", per: "0.5" },
  ],
  MACHINE: [
    { itemNo: "STEEL", per: "2" },
    { itemNo: "CONTROLLER", per: "1" },
  ],
  PANEL: [{ itemNo: "COIL-1000", per: "3" }],
};
const ROUTINGS: Record<
  string,
  { operationNo: number; workCenterCode: string; setup: string; run: string }[]
> = {
  TABLE: [
    { operationNo: 10, workCenterCode: "CNC", setup: "1", run: "0.2" },
    { operationNo: 20, workCenterCode: "ASSY", setup: "0", run: "0.5" },
  ],
  MACHINE: [{ operationNo: 10, workCenterCode: "FIT", setup: "0", run: "14" }],
  PANEL: [],
};

const WIP_ACCOUNT = "1520";
const STOCK_ACCOUNT = "1500";
const FINISHED_ACCOUNT = "1530";
const ABSORPTION_ACCOUNT = "4400";
const INVENTORY_ACCOUNT_NAMES: Record<string, string> = {
  [STOCK_ACCOUNT]: "Tooraine ja materjal",
  [WIP_ACCOUNT]: "Lõpetamata toodang",
  [FINISHED_ACCOUNT]: "Valmistoodang",
  [ABSORPTION_ACCOUNT]: "Kapitaliseeritud tootmiskulud",
};

/** New orders are drawn from MO-100 on, so the seeded orders keep the numbers the spec gives them (MO-1, MO-10, MO-86). */
const FIRST_NEW_ORDER = 100;

function seedItems(): Item[] {
  const item = (
    no: string,
    description: string,
    unit: string,
    productGroup: string,
    tracking: Item["tracking"],
    costingMethod: Item["costingMethod"],
    unitCost: string,
    standard: string | null = null,
  ): Item => ({
    no,
    description,
    unit,
    productGroup,
    tracking,
    costingMethod,
    unitCost,
    standard,
    methodChangedOn: null,
  });
  return [
    // BLANK, COIL-2000 and DOOR are the planning items of MRP51 (mock/planning.ts, spec planning MRP87).
    item("BLANK", "Blank", "PCS", "PRODUCTS", "none", "fifo", "0"),
    item("BOARD", "Board", "PCS", "GOODS", "none", "standard", "4"),
    item("COIL-1000", "Coil 1000 mm", "M", "GOODS", "lot", "fifo", "2"),
    item("COIL-2000", "Coil 2000 mm", "M", "GOODS", "lot", "fifo", "2"),
    item("CONTROLLER", "Controller", "PCS", "GOODS", "serial", "fifo", "200"),
    item("DOOR", "Door", "PCS", "PRODUCTS", "none", "fifo", "0"),
    item("GLUE", "Glue", "KG", "GOODS", "none", "average", "1.5"),
    item("MACHINE", "Machine", "PCS", "PRODUCTS", "serial", "fifo", "0"),
    item("PANEL", "Panel", "PCS", "PRODUCTS", "none", "fifo", "0"),
    item("RESIN", "Resin", "KG", "GOODS", "lot", "fifo", "8.5"),
    item("SCREW", "Screw", "PCS", "GOODS", "none", "average", "0.1"),
    item("STEEL", "Steel", "KG", "GOODS", "none", "fifo", "100.0005"),
    item("TABLE", "Table", "PCS", "PRODUCTS", "lot", "standard", "0", "67.47"),
  ];
}

const LOCATIONS = [{ id: "PLANT", label: "Plant", detail: null }];

/**
 * The seeded orders and postings, for the company `demo`: MO-1 is G-MO1 after MP-1 to MP-3 (spec PW20: WIP 86.63), MO-10
 * is MACHINE 5 released (PW70), MO-85 and MO-86 are released on COIL-1000 with MO-86 short of 28 (PW88).
 */
function seedOrders(): Order[] {
  const companyId = "demo";
  const component = (
    lineNo: number,
    itemNo: string,
    expected: string,
    consumed: string,
    reserved: string,
    value: string,
  ): Component => ({
    lineNo,
    itemNo,
    locationCode: "PLANT",
    expected,
    consumed,
    reserved,
    value,
  });
  return [
    {
      companyId,
      no: "MO-1",
      itemNo: "TABLE",
      locationCode: "PLANT",
      quantity: "10",
      startDate: "2026-11-02",
      dueDate: null,
      status: "released",
      components: [
        component(1, "BOARD", "40", "42", "0", "168"),
        component(2, "SCREW", "160", "160", "0", "16"),
        component(3, "RESIN", "5", "5", "0", "42.5"),
      ],
      operations: [
        {
          operationNo: 10,
          workCenterCode: "CNC",
          expectedHours: "3",
          actualHours: "3.5",
          crewSize: 1,
        },
        {
          operationNo: 20,
          workCenterCode: "ASSY",
          expectedHours: "5",
          actualHours: "5.5",
          crewSize: 1,
        },
      ],
      outputs: [{ lineNo: 1, itemNo: "TABLE", planned: "10", output: "10" }],
      charged: "761.33",
      attributed: "674.7",
      variances: [
        { type: "material-usage", amount: "8" },
        { type: "material-cost", amount: "2" },
        { type: "labour-rate", amount: "11" },
        { type: "labour-efficiency", amount: "30" },
        { type: "machine-rate", amount: "0" },
        { type: "machine-efficiency", amount: "25" },
        { type: "overhead", amount: "10.63" },
        { type: "subcontracting", amount: "0" },
      ],
    },
    {
      companyId,
      no: "MO-10",
      itemNo: "MACHINE",
      locationCode: "PLANT",
      quantity: "5",
      startDate: "2026-11-02",
      dueDate: null,
      status: "released",
      components: [
        component(1, "STEEL", "10", "0", "10", "0"),
        component(2, "CONTROLLER", "5", "0", "5", "0"),
      ],
      operations: [
        {
          operationNo: 10,
          workCenterCode: "FIT",
          expectedHours: "70",
          actualHours: "0",
          crewSize: 1,
        },
      ],
      outputs: [{ lineNo: 1, itemNo: "MACHINE", planned: "5", output: "0" }],
      charged: "0",
      attributed: "0",
      variances: [],
    },
    {
      companyId,
      no: "MO-85",
      itemNo: "PANEL",
      locationCode: "PLANT",
      quantity: "10",
      startDate: "2026-11-20",
      dueDate: null,
      status: "released",
      components: [component(1, "COIL-1000", "30", "0", "28", "0")],
      operations: [],
      outputs: [{ lineNo: 1, itemNo: "PANEL", planned: "10", output: "0" }],
      charged: "0",
      attributed: "0",
      variances: [],
    },
    {
      companyId,
      no: "MO-86",
      itemNo: "PANEL",
      locationCode: "PLANT",
      quantity: "10",
      startDate: "2026-11-20",
      dueDate: null,
      status: "released",
      components: [component(1, "COIL-1000", "30", "0", "2", "0")],
      operations: [],
      outputs: [{ lineNo: 1, itemNo: "PANEL", planned: "10", output: "0" }],
      charged: "0",
      attributed: "0",
      variances: [],
    },
    // RDN10 committed (spec reservation-due-date-numbering-rules RDN16, #626): the company binds
    // manufacturing.reserve-material to toy.priority, which holds MO-91 back (reserved 0, shortage 30) and gives MO-92 its
    // built-in answer (reserved 30). Both lines carry the rule. On COIL-2000, so MO-85's and MO-86's COIL-1000 story is untouched.
    {
      companyId,
      no: "MO-91",
      itemNo: "BLANK",
      locationCode: "PLANT",
      quantity: "10",
      startDate: "2026-12-08",
      dueDate: "2026-12-09",
      status: "released",
      components: [{ ...component(1, "COIL-2000", "30", "0", "0", "0"), rule: "toy.priority" }],
      operations: [],
      outputs: [{ lineNo: 1, itemNo: "BLANK", planned: "10", output: "0" }],
      charged: "0",
      attributed: "0",
      variances: [],
    },
    {
      companyId,
      no: "MO-92",
      itemNo: "BLANK",
      locationCode: "PLANT",
      quantity: "10",
      startDate: "2026-12-05",
      dueDate: "2026-12-06",
      status: "released",
      components: [{ ...component(1, "COIL-2000", "30", "0", "30", "0"), rule: "toy.priority" }],
      operations: [],
      outputs: [{ lineNo: 1, itemNo: "BLANK", planned: "10", output: "0" }],
      charged: "0",
      attributed: "0",
      variances: [],
    },
  ];
}

function seedPostings(): Posting[] {
  const companyId = "demo";
  const line = (
    n: number,
    itemNo: string | null,
    orderLine: number,
    quantity: string,
    hours: string,
    lot: string | null,
    value: string,
  ): PostingLine => ({
    line: n,
    itemNo,
    orderLine,
    quantity,
    hours,
    lot,
    serials: [],
    forUnit: null,
    value,
  });
  return [
    {
      companyId,
      no: "MP-1",
      orderNo: "MO-1",
      kind: "consumption",
      postingDate: "2026-11-03",
      reversedOn: null,
      lines: [
        line(1, "BOARD", 1, "42", "0", null, "168"),
        line(2, "SCREW", 2, "160", "0", null, "16"),
        line(3, "RESIN", 3, "5", "0", "L-R1", "42.5"),
      ],
      value: "226.5",
    },
    {
      companyId,
      no: "MP-2",
      orderNo: "MO-1",
      kind: "time",
      postingDate: "2026-11-04",
      reversedOn: null,
      lines: [
        line(1, null, 10, "0", "3.5", null, "350"),
        line(2, null, 20, "0", "5.5", null, "176"),
      ],
      value: "526",
    },
    {
      companyId,
      no: "MP-3",
      orderNo: "MO-1",
      kind: "output",
      postingDate: "2026-11-05",
      reversedOn: null,
      lines: [line(1, "TABLE", 1, "10", "0", "T-1", "674.7")],
      value: "674.7",
    },
  ];
}

/** A decimal as the read models give it: a JSON number. */
const num = (value: string) => Number(value);
const money = (value: string) => roundDecimal(value, 2);
const sub = (a: string, b: string) =>
  addDecimals(a, b.startsWith("-") ? b.slice(1) : `-${b}`);
const max0 = (value: string) => (compareDecimals(value, "0") < 0 ? "0" : value);
const text = (v: unknown) =>
  typeof v === "string" ? v.trim() : typeof v === "number" ? String(v) : "";
const decimalOf = (v: unknown) =>
  /^-?\d+(\.\d+)?$/.test(text(v)) ? text(v) : null;
const isDate = (v: string) => /^\d{4}-\d{2}-\d{2}$/.test(v);
const linesOf = (v: unknown): Payload[] =>
  Array.isArray(v)
    ? v.filter((l): l is Payload => typeof l === "object" && l !== null)
    : [];

function refused(commandId: string, errors: TypedError[]): ProductionOutcome {
  return {
    result: {
      status: "refused",
      commandId,
      events: [],
      journalLines: [],
      numbers: [],
      errors,
      warnings: [],
    },
  };
}

const error = (
  code: string,
  message: string,
  field: string | null,
  rule: string,
  suggestion: TypedError["suggestion"] = null,
): TypedError => ({ code, message, field, rule, suggestion });

export class ProductionMock {
  private items = seedItems();
  private orders = seedOrders();
  private postings = seedPostings();

  reset(): void {
    this.items = seedItems();
    this.orders = seedOrders();
    this.postings = seedPostings();
  }

  // ---------- Lists ----------

  /**
   * The rows of a production list for the company, or null when the query is not production's. The boolean and the
   * effect's filters are applied here (the generic list filter compares text); the rest of `params` is left to it.
   */
  rows(
    query: string,
    companyId: string,
    params: URLSearchParams,
  ): { rows: Row[]; params: URLSearchParams } | null {
    const rest = new URLSearchParams(params);
    const flag = (name: string) => {
      const value = rest.get(name);
      rest.delete(name);
      return value === null ? null : value === "true";
    };
    const orders = this.orders.filter((o) => o.companyId === companyId);
    switch (query) {
      case "production.order-list":
        return { rows: orders.map((o) => this.orderRow(o)), params: rest };
      case "production.posting-list": {
        const reversed = flag("reversed");
        const itemNo = rest.get("itemNo");
        rest.delete("itemNo");
        return {
          rows: this.postings
            .filter(
              (p) =>
                p.companyId === companyId &&
                (reversed === null || (p.reversedOn !== null) === reversed),
            )
            .filter(
              (p) =>
                itemNo === null || p.lines.some((l) => l.itemNo === itemNo),
            )
            .map((p) => ({
              id: p.no,
              no: p.no,
              postingDate: p.postingDate,
              kind: p.kind,
              orderNo: p.orderNo,
              value: num(p.value),
              reversed: p.reversedOn !== null,
              itemNo: null,
            })),
          params: rest,
        };
      }
      case "production.wip": {
        const closed = flag("closed") === true;
        return {
          rows: orders
            .filter(
              (o) => (o.status === "closed") === closed && o.status !== "draft",
            )
            .map((o) => {
              const item = this.item(o.itemNo);
              return {
                id: o.no,
                orderNo: o.no,
                itemNo: o.itemNo,
                description: item?.description ?? null,
                status: o.status,
                charged: num(money(o.charged)),
                attributed: num(money(o.attributed)),
                wip: num(money(sub(o.charged, o.attributed))),
                reversalDifference: 0,
                costPending: false,
                closed: null,
              };
            }),
          params: rest,
        };
      }
      case "production.wip-reconciliation": {
        flag("differenceOnly");
        return {
          rows: orders
            .filter((o) => o.status === "released")
            .map((o) => ({
              id: o.no,
              orderNo: o.no,
              ledgerWip: num(money(sub(o.charged, o.attributed))),
              charged: num(money(o.charged)),
              attributed: num(money(o.attributed)),
              difference: 0,
              differenceOnly: null,
            })),
          params: rest,
        };
      }
      case "production.absorption":
        return {
          rows: [
            {
              id: "2026-11:CNC:OH-CNC",
              period: "2026-11-01",
              workCenterCode: "CNC",
              ruleCode: "OH-CNC",
              hours: 3.5,
              labour: 105,
              machine: 175,
              overhead: 70,
              normalCapacityHours: null,
              actualFixedOverhead: null,
              volumeVariance: null,
              settlement: null,
              warnings: [],
            },
            {
              id: "2026-11:ASSY:",
              period: "2026-11-01",
              workCenterCode: "ASSY",
              ruleCode: null,
              hours: 5.5,
              labour: 176,
              machine: 0,
              overhead: 0,
              normalCapacityHours: null,
              actualFixedOverhead: null,
              volumeVariance: null,
              settlement: null,
              warnings: [],
            },
          ],
          params: rest,
        };
      case "production.unit-costs":
        return { rows: this.unitCosts(companyId), params: rest };
      case "production.fixed-overhead-actual":
        // The settle fixed overhead form's preview (no fixed overhead rule in the mock).
        rest.delete("ruleCode");
        rest.delete("period");
        return { rows: [], params: rest };
      case "stock.reservations":
        return {
          rows: orders
            .filter((o) => o.status === "released")
            .flatMap((o) =>
              o.components
                .filter((c) => compareDecimals(c.reserved, "0") > 0)
                .map((c) => ({
                  id: `${o.no}:${c.lineNo}`,
                  itemNo: c.itemNo,
                  locationCode: c.locationCode,
                  orderNo: o.no,
                  componentLineNo: c.lineNo,
                  lot: null,
                  quantity: num(c.reserved),
                  creationSequence: 1,
                })),
            ),
          params: rest,
        };
      case "work-center.list":
        return {
          rows: Object.keys(WORK_CENTER_RATES).map((code) => ({
            id: code,
            code,
            name: code,
            kind: "internal",
            blocked: false,
          })),
          params: rest,
        };
      case "item.costing-method-change-effect": {
        // PW101's effect: GLUE at PLANT on 1 Jan 2027, the date of the change. The mock has it for that date only.
        const itemNo = rest.get("itemNo");
        const date = rest.get("date");
        rest.delete("itemNo");
        rest.delete("date");
        if (!itemNo || !date) return { rows: [], params: rest };
        const rows =
          itemNo === "GLUE" &&
          date === "2027-01-01" &&
          this.item("GLUE")?.costingMethod === "average"
            ? [
                {
                  id: "GLUE:PLANT",
                  itemNo: "GLUE",
                  locationCode: "PLANT",
                  quantity: 100,
                  carrying: 150,
                  fifoValue: 200,
                  difference: 50,
                  date,
                },
              ]
            : [];
        return { rows, params: rest };
      }
      default:
        return null;
    }
  }

  private orderRow(o: Order): Row {
    return {
      id: o.no,
      orderNo: o.no,
      itemNo: o.itemNo,
      description: this.item(o.itemNo)?.description ?? null,
      locationCode: o.locationCode,
      status: o.status,
      startDate: o.startDate,
      dueDate: o.dueDate,
      quantity: num(o.quantity),
      outputQuantity: num(
        o.outputs.reduce((s, x) => addDecimals(s, x.output), "0"),
      ),
    };
  }

  /** One row per output line posted (and not reversed): its share of the charged cost, against the standard. */
  private unitCosts(companyId: string): Row[] {
    return this.postings
      .filter(
        (p) =>
          p.companyId === companyId &&
          p.kind === "output" &&
          p.reversedOn === null,
      )
      .flatMap((p) => {
        const order = this.orders.find(
          (o) => o.companyId === companyId && o.no === p.orderNo,
        );
        return p.lines.map((l) => {
          const variance = order ? money(sub(order.charged, l.value)) : "0";
          const standard = this.item(l.itemNo ?? "")?.standard ?? null;
          return {
            id: `${p.orderNo}:${p.no}:${l.line}`,
            orderNo: p.orderNo,
            version: 1,
            line: l.line,
            documentNo: p.no,
            postingDate: p.postingDate,
            itemNo: l.itemNo,
            lot: l.lot,
            serial: l.serials[0] ?? null,
            quantity: num(l.quantity),
            direct: 0,
            shared: num(order ? money(order.charged) : l.value),
            attributed: num(order ? money(order.charged) : l.value),
            standard: standard ? num(l.value) : null,
            variance: standard ? num(variance) : null,
            variances:
              order?.variances.map((v) => ({
                type: v.type,
                amount: num(v.amount),
              })) ?? [],
            recognised: num(l.value),
            reversalDifference: null,
            reversedOn: null,
            onHand: true,
            shipmentNo: null,
            shipmentEntity: null,
            customerName: null,
            customerId: null,
          };
        });
      });
  }

  // ---------- Lookups ----------

  /** The options of a production lookup, or null when the entity is not production's. */
  lookup(
    entity: string,
    q: string,
    params: URLSearchParams,
    companyId: string,
  ): { id: string; label: string; detail: string | null }[] | null {
    const matches = (o: { id: string; label: string; detail: string | null }) =>
      q === "" ||
      o.id.toLowerCase().startsWith(q) ||
      o.label.toLowerCase().includes(q) ||
      (o.detail ?? "").toLowerCase().includes(q);
    const order = this.orders.find(
      (o) => o.companyId === companyId && o.no === params.get("orderNo"),
    );
    switch (entity) {
      case "item":
        return this.items
          .map((i) => ({ id: i.no, label: i.description, detail: i.unit }))
          .filter(matches);
      case "location":
        return LOCATIONS.filter(matches);
      case "production-order":
        return this.orders
          .filter((o) => o.companyId === companyId)
          .map((o) => ({
            id: o.no,
            label: o.no,
            detail: `${o.itemNo} · ${o.quantity} · ${o.locationCode}`,
          }))
          .filter(matches);
      case "production-component-line":
        return (order?.components ?? [])
          .map((c) => ({
            id: String(c.lineNo),
            label: `${c.lineNo} · ${c.itemNo}`,
            detail: `${max0(sub(c.expected, c.consumed))} · ${c.locationCode}`,
          }))
          .filter(matches);
      case "production-operation":
        return (order?.operations ?? [])
          .map((o) => ({
            id: String(o.operationNo),
            label: `${o.operationNo} · ${o.workCenterCode}`,
            detail: `${roundDecimal(o.expectedHours, 1)} h`,
          }))
          .filter(matches);
      case "production-output-line":
        return (order?.outputs ?? [])
          .map((o) => ({
            id: String(o.lineNo),
            label: `${o.lineNo} · ${o.itemNo}`,
            detail: `${o.output} / ${o.planned}`,
          }))
          .filter(matches);
      case "production-component-lot":
      case "work-center":
        return Object.keys(WORK_CENTER_RATES)
          .map((code) => ({ id: code, label: code, detail: null }))
          .filter((o) => entity === "work-center" && matches(o));
      case "overhead-rule":
        return [{ id: "OH-CNC", label: "OH-CNC", detail: "10 / h" }].filter(
          matches,
        );
      default:
        return null;
    }
  }

  // ---------- Records ----------

  /** A production record (`production-order`, `production-posting`, `item`) as GET /records gives it, or undefined when the entity is not production's. */
  record(
    entity: string,
    id: string,
    companyId: string,
  ):
    | {
        id: string;
        entity: string;
        stream: string;
        version: number;
        values: Row;
      }
    | null
    | undefined {
    switch (entity) {
      case "production-order": {
        const o = this.orders.find(
          (x) => x.companyId === companyId && x.no === id,
        );
        return o
          ? {
              id,
              entity,
              stream: orderStream(companyId, o.no),
              version: 1,
              values: this.orderValues(o),
            }
          : null;
      }
      case "production-posting": {
        const p = this.postings.find(
          (x) => x.companyId === companyId && x.no === id,
        );
        if (!p) return null;
        const order = this.orders.find(
          (o) => o.companyId === companyId && o.no === p.orderNo,
        );
        return {
          id,
          entity,
          stream: postingStream(companyId, p.no),
          version: p.reversedOn ? 2 : 1,
          values: {
            no: p.no,
            status: p.reversedOn ? "reversed" : "posted",
            orderNo: p.orderNo,
            kind: p.kind,
            postingDate: p.postingDate,
            reversedOn: p.reversedOn,
            lines: p.lines.map((l) => ({
              ...l,
              quantity: num(l.quantity),
              hours: num(l.hours),
              labourHours: num(l.hours),
              value: num(l.value),
            })),
            orderOpen: order && order.status !== "closed" ? "true" : "false",
          },
        };
      }
      case "item": {
        const i = this.items.find((x) => x.no === id);
        return i
          ? {
              id,
              entity,
              stream: `inventory.item/${companyId}:${i.no}`,
              version: i.methodChangedOn ? 2 : 1,
              values: {
                no: i.no,
                description: i.description,
                unit: i.unit,
                productGroup: i.productGroup,
                tracking: i.tracking,
                costingMethod: i.costingMethod,
                blocked: false,
                lotAttributes: [],
                lengthIsQuantity: false,
                methodChangedOn: i.methodChangedOn,
              },
            }
          : null;
      }
      default:
        return undefined;
    }
  }

  /** The production-order read model's values (ProductionOrderView), with the hidden prefills of its actions. */
  private orderValues(o: Order): Row {
    const item = this.item(o.itemNo);
    const released = o.status === "released";
    const postings = this.postings.filter(
      (p) => p.companyId === o.companyId && p.orderNo === o.no,
    );
    const live = postings.filter((p) => p.reversedOn === null);
    const outputQuantity = o.outputs.reduce(
      (s, x) => addDecimals(s, x.output),
      "0",
    );
    const open = (c: Component) => max0(sub(c.expected, c.consumed));
    const shortage = (c: Component) =>
      released ? max0(sub(open(c), c.reserved)) : "0";
    const standard = item?.standard ?? null;
    const unsettled = o.variances.reduce(
      (s, v) => addDecimals(s, v.amount),
      "0",
    );
    const warnings: TypedError[] = o.components
      .filter((c) => compareDecimals(shortage(c), "0") > 0)
      .map((c) => ({
        code: "reservation.short",
        message: `Line ${c.lineNo} is short of ${shortage(c)} ${c.itemNo}.`,
        field: "components",
        rule: "reservation-covers-open",
        args: { line: String(c.lineNo), item: c.itemNo, shortage: shortage(c) },
        suggestion: null,
      }));
    return {
      no: o.no,
      status: o.status,
      itemNo: o.itemNo,
      description: item?.description ?? null,
      locationCode: o.locationCode,
      quantity: num(o.quantity),
      outputQuantity: num(outputQuantity),
      startDate: o.startDate,
      dueDate: o.dueDate,
      sharing: "planned",
      progress: null,
      bomVersion: BOMS[o.itemNo] ? "V1" : null,
      routingVersion: ROUTINGS[o.itemNo] ? "V1" : null,
      costVersion: o.status !== "draft" && standard ? "STD-2026" : null,
      standardCost: o.status !== "draft" && standard ? num(standard) : null,
      charged: num(money(o.charged)),
      attributed: num(money(o.attributed)),
      wip: num(money(sub(o.charged, o.attributed))),
      abnormalLoss: 0,
      reversalDifference: 0,
      unsettledVariance:
        standard && o.variances.length > 0 ? num(money(unsettled)) : null,
      costPending: false,
      variancesUnsettledFrom:
        standard && o.variances.length > 0 ? "2026-11-01" : null,
      dimensions: [],
      components: o.components.map((c) => ({
        lineNo: c.lineNo,
        itemNo: c.itemNo,
        locationCode: c.locationCode,
        expectedQuantity: num(c.expected),
        consumedQuantity: num(c.consumed),
        openQuantity: num(open(c)),
        reserved: num(c.reserved),
        shortage: num(shortage(c)),
        value: num(money(c.value)),
        unplanned: false,
        reservedByRule: c.rule ?? null,
      })),
      operations: o.operations.map((x) => ({
        operationNo: x.operationNo,
        workCenterCode: x.workCenterCode,
        expectedHours: num(x.expectedHours),
        actualHours: num(x.actualHours),
        crewSize: x.crewSize,
        subcontractPrice: null,
      })),
      outputs: o.outputs.map((x) => ({
        lineNo: x.lineNo,
        itemNo: x.itemNo,
        role: "main",
        plannedQuantity: num(x.planned),
        outputQuantity: num(x.output),
      })),
      costByElement: [],
      variances: standard
        ? o.variances.map((v) => ({
            type: v.type,
            amount: num(v.amount),
            settled: 0,
            unsettled: num(v.amount),
          }))
        : [],
      inputs: live
        .filter((p) => p.kind === "consumption")
        .flatMap((p) =>
          p.lines.map((l) => ({
            itemNo: l.itemNo,
            lot: l.lot,
            serial: l.serials[0] ?? null,
            quantity: num(l.quantity),
          })),
        ),
      produced: live
        .filter((p) => p.kind === "output")
        .flatMap((p) =>
          p.lines.map((l) => ({
            itemNo: l.itemNo,
            lot: l.lot,
            serial: l.serials[0] ?? null,
            quantity: num(l.quantity),
          })),
        ),
      warnings,
      canChange: String(o.status === "draft"),
      canCancel: String(
        o.status === "draft" || (released && postings.length === 0),
      ),
      canReportProgress: "false",
      canUpdateCost: "false",
      hasReservations: String(
        o.components.some((c) => compareDecimals(c.reserved, "0") > 0),
      ),
      // The open quantities, as the server prefills Post consumption, Post time and Post output (PW25-PW28).
      consumptionLines: released
        ? o.components
            .filter((c) => compareDecimals(open(c), "0") > 0)
            .map((c) => ({
              componentLineNo: c.lineNo,
              quantity: num(open(c)),
              locationCode: c.locationCode,
              lot: null,
            }))
        : [],
      timeLines: released
        ? o.operations
            .filter(
              (x) =>
                compareDecimals(sub(x.expectedHours, x.actualHours), "0") > 0,
            )
            .map((x) => ({
              operationNo: x.operationNo,
              hours: num(sub(x.expectedHours, x.actualHours)),
            }))
        : [],
      outputLines: released
        ? o.outputs
            .filter((x) => compareDecimals(sub(x.planned, x.output), "0") > 0)
            .map((x) => ({
              outputLineNo: x.lineNo,
              quantity: num(sub(x.planned, x.output)),
            }))
        : [],
      progressPrefill: null,
      nextFromVersion: null,
      nextSources: null,
    };
  }

  private item(no: string): Item | undefined {
    return this.items.find((i) => i.no === no);
  }

  // ---------- Commands ----------

  /** Runs a production command, or returns null when the command is not production's (the mock's other commands run). */
  run(
    name: string,
    p: Payload,
    companyId: string,
    simulate: boolean,
  ): ProductionOutcome | null {
    const commandId = text(p.commandId);
    switch (name) {
      case "production.create-order":
        return this.createOrder(p, companyId, simulate, commandId);
      case "production.change-order":
        return this.withOrder(p, companyId, commandId, (o) =>
          this.changeOrder(o, p, simulate, commandId),
        );
      case "production.release-order":
        return this.withOrder(p, companyId, commandId, (o) =>
          this.release(o, p, simulate, commandId),
        );
      case "production.post-consumption":
      case "production.post-time":
      case "production.post-output":
        return this.withOrder(p, companyId, commandId, (o) =>
          this.post(
            o,
            name.slice("production.post-".length) as Posting["kind"],
            p,
            simulate,
            commandId,
          ),
        );
      case "production.reverse-posting":
        return this.reverse(p, companyId, simulate, commandId);
      case "item.change-costing-method":
        return this.changeCostingMethod(p, companyId, simulate, commandId);
      default:
        return null;
    }
  }

  private withOrder(
    p: Payload,
    companyId: string,
    commandId: string,
    then: (o: Order) => ProductionOutcome,
  ): ProductionOutcome {
    const no = text(p.orderNo);
    const order = this.orders.find(
      (o) => o.companyId === companyId && o.no === no,
    );
    if (!order)
      return refused(commandId, [
        error(
          "production.order-not-found",
          `There is no production order ${no}.`,
          "orderNo",
          "order-exists",
        ),
      ]);
    return then(order);
  }

  private nextOrderNo(companyId: string): string {
    const drawn = this.orders
      .filter((o) => o.companyId === companyId)
      .map((o) => Number(o.no.slice(3)));
    return `MO-${Math.max(FIRST_NEW_ORDER - 1, ...drawn.filter((n) => n >= FIRST_NEW_ORDER)) + 1}`;
  }

  /**
   * Draft orders another module's command creates as its follow-ups (planning.accept-proposals, mock/planning.ts): the
   * numbers they draw in order, their production.order-created events, and how to add them. Components and operations
   * are left empty: the mock has no BOM for the planned items.
   */
  draftOrders(
    companyId: string,
    specs: readonly { itemNo: string; locationCode: string; quantity: string; startDate: string; dueDate: string | null; sourceRef: string }[],
  ): { numbers: string[]; events: EventSummary[]; apply: () => void } {
    const first = Number(this.nextOrderNo(companyId).slice(3));
    const orders: Order[] = specs.map((spec, i) => ({
      companyId,
      no: `MO-${first + i}`,
      itemNo: spec.itemNo,
      locationCode: spec.locationCode,
      quantity: spec.quantity,
      startDate: spec.startDate,
      dueDate: spec.dueDate,
      status: "draft",
      components: [],
      operations: [],
      outputs: [{ lineNo: 1, itemNo: spec.itemNo, planned: spec.quantity, output: "0" }],
      charged: "0",
      attributed: "0",
      variances: [],
    }));
    return {
      numbers: orders.map((o) => o.no),
      events: orders.map((o, i) => ({
        type: "production.order-created",
        stream: orderStream(companyId, o.no),
        data: { orderNo: o.no, itemNo: o.itemNo, locationCode: o.locationCode, startDate: o.startDate, quantity: num(o.quantity), sourceRef: specs[i]!.sourceRef },
      })),
      apply: () => {
        this.orders.push(...orders);
      },
    };
  }

  private nextPostingNo(companyId: string): string {
    const drawn = this.postings
      .filter((p) => p.companyId === companyId)
      .map((p) => Number(p.no.slice(3)));
    return `MP-${Math.max(0, ...drawn) + 1}`;
  }

  private createOrder(
    p: Payload,
    companyId: string,
    simulate: boolean,
    commandId: string,
  ): ProductionOutcome {
    const itemNo = text(p.itemNo);
    const quantity = decimalOf(p.quantity);
    const startDate = text(p.startDate);
    const errors: TypedError[] = [];
    if (!this.item(itemNo))
      errors.push(
        error(
          "production.item-not-found",
          `There is no item ${itemNo}.`,
          "itemNo",
          "item-exists",
        ),
      );
    else if (!BOMS[itemNo])
      errors.push(
        error(
          "production.bom-missing",
          `${itemNo} has no certified BOM version on the start date.`,
          "itemNo",
          "bom-certified",
          {
            command: "bom.certify",
            reason: "Certify a BOM version of the item first.",
          },
        ),
      );
    if (quantity === null || compareDecimals(quantity, "0") <= 0)
      errors.push(
        error(
          "production.quantity-invalid",
          "The quantity must be greater than 0.",
          "quantity",
          "quantity-positive",
        ),
      );
    if (!isDate(startDate))
      errors.push(
        error(
          "contract.invalid-payload",
          "Enter the start date.",
          "startDate",
          "required",
        ),
      );
    if (errors.length > 0) return refused(commandId, errors);
    const no = this.nextOrderNo(companyId);
    const q = quantity!;
    // The mock is lenient on the location (contract validation is the server's): the item's plant when left empty.
    const locationCode = text(p.locationCode) || "PLANT";
    const order: Order = {
      companyId,
      no,
      itemNo,
      locationCode,
      quantity: q,
      startDate,
      dueDate: text(p.dueDate) || null,
      status: "draft",
      components: BOMS[itemNo]!.map((b, i) => ({
        lineNo: i + 1,
        itemNo: b.itemNo,
        locationCode,
        expected: multiplyDecimals(b.per, q),
        consumed: "0",
        reserved: "0",
        value: "0",
      })),
      operations: (ROUTINGS[itemNo] ?? []).map((r) => ({
        operationNo: r.operationNo,
        workCenterCode: r.workCenterCode,
        expectedHours: addDecimals(r.setup, multiplyDecimals(r.run, q)),
        actualHours: "0",
        crewSize: 1,
      })),
      outputs: [{ lineNo: 1, itemNo, planned: q, output: "0" }],
      charged: "0",
      attributed: "0",
      variances: [],
    };
    const event: EventSummary = {
      type: "production.order-created",
      stream: orderStream(companyId, no),
      data: { orderNo: no, itemNo, locationCode, startDate, quantity: num(q) },
    };
    return {
      result: this.result(
        simulate,
        commandId,
        [event],
        [],
        [{ series: "MO", number: no, preview: simulate }],
      ),
      events: [event],
      apply: () => {
        this.orders.push(order);
      },
    };
  }

  private changeOrder(
    o: Order,
    p: Payload,
    simulate: boolean,
    commandId: string,
  ): ProductionOutcome {
    if (o.status === "closed") {
      return refused(commandId, [
        error(
          "production.order-closed",
          `Production order ${o.no} is closed.`,
          "orderNo",
          "order-open",
        ),
      ]);
    }
    const nextStart = text(p.startDate) || o.startDate;
    const nextDue =
      p.dueDate === undefined ? o.dueDate : text(p.dueDate) || null;
    if (nextDue && nextDue < nextStart) {
      return refused(commandId, [
        error(
          "production.date-invalid",
          "Due date cannot be earlier than start date.",
          "dueDate",
          "due-after-start",
        ),
      ]);
    }
    const event: EventSummary = {
      type: "production.order-changed",
      stream: orderStream(o.companyId, o.no),
      data: {
        orderNo: o.no,
        startDate: nextStart,
        dueDate: nextDue,
      },
    };
    return {
      result: this.result(simulate, commandId, [event], [], []),
      events: [event],
      apply: () => {
        o.startDate = nextStart;
        o.dueDate = nextDue;
      },
    };
  }

  private release(
    o: Order,
    p: Payload,
    simulate: boolean,
    commandId: string,
  ): ProductionOutcome {
    if (o.status !== "draft")
      return refused(commandId, [
        error(
          "production.order-not-draft",
          `Production order ${o.no} is already released.`,
          "orderNo",
          "order-draft",
        ),
      ]);
    const postingDate = text(p.postingDate);
    const stream = orderStream(o.companyId, o.no);
    const events: EventSummary[] = [
      {
        type: "production.order-released",
        stream,
        data: { orderNo: o.no, postingDate },
      },
      ...o.components.map((c) => ({
        type: "production.material-reserved",
        stream,
        data: {
          orderNo: o.no,
          componentLineNo: c.lineNo,
          itemNo: c.itemNo,
          quantity: num(c.expected),
          shortage: 0,
        },
      })),
    ];
    return {
      result: this.result(simulate, commandId, events, [], []),
      events,
      apply: () => {
        o.status = "released";
        for (const c of o.components) c.reserved = c.expected;
      },
    };
  }

  /** Post consumption, time or output: a posting MP-n with its entry (consumption and time into WIP, output out of it). */
  private post(
    o: Order,
    kind: Posting["kind"],
    p: Payload,
    simulate: boolean,
    commandId: string,
  ): ProductionOutcome {
    if (o.status !== "released") {
      return refused(commandId, [
        error(
          "production.order-not-released",
          `Production order ${o.no} is not released.`,
          "orderNo",
          "order-released",
          {
            command: "production.release-order",
            reason: "Release the order first.",
          },
        ),
      ]);
    }
    const postingDate = text(p.postingDate);
    if (!isDate(postingDate))
      return refused(commandId, [
        error(
          "contract.invalid-payload",
          "Enter the posting date.",
          "postingDate",
          "required",
        ),
      ]);
    const input = linesOf(p.lines);
    if (input.length === 0)
      return refused(commandId, [
        error(
          "production.lines-required",
          "Post at least one line.",
          "lines",
          "lines-required",
        ),
      ]);
    const errors: TypedError[] = [];
    const lines: PostingLine[] = [];
    input.forEach((l, index) => {
      const at = (field: string) => `lines[${index}].${field}`;
      const serials = Array.isArray(l.serials)
        ? l.serials.map(text).filter(Boolean)
        : [];
      const forUnit =
        typeof l.forUnit === "object" && l.forUnit !== null
          ? (l.forUnit as Payload)
          : null;
      const unit = forUnit
        ? text(forUnit.serial) || text(forUnit.lot) || null
        : null;
      if (kind === "time") {
        const op = o.operations.find(
          (x) => String(x.operationNo) === text(l.operationNo),
        );
        const hours = decimalOf(l.hours);
        if (!op)
          errors.push(
            error(
              "production.operation-not-found",
              `Production order ${o.no} has no operation ${text(l.operationNo)}.`,
              at("operationNo"),
              "operation-exists",
            ),
          );
        if (hours === null || compareDecimals(hours, "0") <= 0)
          errors.push(
            error(
              "production.quantity-invalid",
              "The hours must be greater than 0.",
              at("hours"),
              "quantity-positive",
            ),
          );
        if (op && hours !== null) {
          lines.push({
            line: index + 1,
            itemNo: null,
            orderLine: op.operationNo,
            quantity: "0",
            hours,
            lot: null,
            serials,
            forUnit: unit,
            value: money(
              multiplyDecimals(
                hours,
                WORK_CENTER_RATES[op.workCenterCode] ?? "0",
              ),
            ),
          });
        }
        return;
      }
      const quantity = decimalOf(l.quantity);
      if (quantity === null || compareDecimals(quantity, "0") <= 0)
        errors.push(
          error(
            "production.quantity-invalid",
            "The quantity must be greater than 0.",
            at("quantity"),
            "quantity-positive",
          ),
        );
      if (kind === "consumption") {
        const c = o.components.find(
          (x) => String(x.lineNo) === text(l.componentLineNo),
        );
        if (!c)
          errors.push(
            error(
              "production.component-not-found",
              `Production order ${o.no} has no component line ${text(l.componentLineNo)}.`,
              at("componentLineNo"),
              "component-exists",
            ),
          );
        if (c && quantity !== null) {
          const unitCost = this.item(c.itemNo)?.unitCost ?? "0";
          lines.push({
            line: index + 1,
            itemNo: c.itemNo,
            orderLine: c.lineNo,
            quantity,
            hours: "0",
            lot: text(l.lot) || null,
            serials,
            forUnit: unit,
            value: money(multiplyDecimals(quantity, unitCost)),
          });
        }
        return;
      }
      const out = o.outputs.find(
        (x) => String(x.lineNo) === text(l.outputLineNo),
      );
      if (!out)
        errors.push(
          error(
            "production.output-line-not-found",
            `Production order ${o.no} has no output line ${text(l.outputLineNo)}.`,
            at("outputLineNo"),
            "output-line-exists",
          ),
        );
      if (out && quantity !== null) {
        const standard = this.item(out.itemNo)?.standard;
        // Standard-cost output leaves WIP at standard; actual-cost output takes the order's remaining cost by quantity.
        const remaining = max0(sub(o.charged, o.attributed));
        const open = max0(
          sub(
            o.quantity,
            o.outputs.reduce((s, x) => addDecimals(s, x.output), "0"),
          ),
        );
        const value = standard
          ? money(multiplyDecimals(quantity, standard))
          : compareDecimals(open, "0") > 0 &&
              compareDecimals(quantity, open) < 0
            ? money(
                multiplyDecimals(
                  remaining,
                  roundDecimal(String(Number(quantity) / Number(open)), 6),
                ),
              )
            : money(remaining);
        lines.push({
          line: index + 1,
          itemNo: out.itemNo,
          orderLine: out.lineNo,
          quantity,
          hours: "0",
          lot: text(l.lot) || null,
          serials,
          forUnit: unit,
          value,
        });
      }
    });
    if (errors.length > 0) return refused(commandId, errors);

    const no = this.nextPostingNo(o.companyId);
    const total = money(lines.reduce((s, l) => addDecimals(s, l.value), "0"));
    const posting: Posting = {
      companyId: o.companyId,
      no,
      orderNo: o.no,
      kind,
      postingDate,
      reversedOn: null,
      lines,
      value: total,
    };
    const ledger = this.ledgerLines(posting);
    const events: EventSummary[] = [
      {
        type: "production.posted",
        stream: orderStream(o.companyId, o.no),
        data: {
          documentNo: no,
          orderNo: o.no,
          kind,
          postingDate,
          lines: lines.map((l) => ({
            ...l,
            quantity: num(l.quantity),
            hours: num(l.hours),
            value: num(l.value),
          })),
        },
      },
      ...lines
        .filter((l) => l.itemNo !== null)
        .map((l) => ({
          type: "stock.movement-posted",
          stream: `inventory.stock/${o.companyId}:${l.itemNo}:${o.locationCode}`,
          data: {
            itemNo: l.itemNo,
            locationCode: o.locationCode,
            documentNo: no,
            kind,
            postingDate,
          },
        })),
      {
        type: "record.saved",
        stream: postingStream(o.companyId, no),
        data: {
          documentNo: no,
          orderNo: o.no,
          kind,
          postingDate,
          reversedOn: null,
        },
      },
    ];
    return {
      result: this.result(simulate, commandId, events, ledger, [
        { series: "MP", number: no, preview: simulate },
      ]),
      events,
      entries: [
        { postingDate, documentNo: no, description: null, lines: ledger },
      ],
      apply: () => {
        this.postings.push(posting);
        this.applyPosting(o, posting, 1);
      },
    };
  }

  /** The order's quantities and cost after a posting (sign 1) or its reversal (sign -1). */
  private applyPosting(o: Order, posting: Posting, sign: 1 | -1): void {
    const signed = (v: string) => (sign === 1 ? v : `-${v}`);
    for (const l of posting.lines) {
      if (posting.kind === "consumption") {
        const c = o.components.find((x) => x.lineNo === l.orderLine);
        if (!c) continue;
        c.consumed = addDecimals(c.consumed, signed(l.quantity));
        c.value = addDecimals(c.value, signed(l.value));
        // A consumption uses the reservation up; a reversal does not restore it (M2).
        if (sign === 1) c.reserved = max0(sub(c.reserved, l.quantity));
        o.charged = addDecimals(o.charged, signed(l.value));
      } else if (posting.kind === "time") {
        const op = o.operations.find((x) => x.operationNo === l.orderLine);
        if (op) op.actualHours = addDecimals(op.actualHours, signed(l.hours));
        o.charged = addDecimals(o.charged, signed(l.value));
      } else {
        const out = o.outputs.find((x) => x.lineNo === l.orderLine);
        if (out) out.output = addDecimals(out.output, signed(l.quantity));
        o.attributed = addDecimals(o.attributed, signed(l.value));
      }
    }
  }

  /** The posting's entry: consumption 1520 / 1500, time 1520 / 4400, output 1530 / 1520, by line. */
  private ledgerLines(
    posting: Posting,
    sign: 1 | -1 = 1,
  ): ProductionLedgerLine[] {
    const line = (account: string, amount: string): ProductionLedgerLine => ({
      account,
      accountName: INVENTORY_ACCOUNT_NAMES[account] ?? null,
      amount:
        sign === 1
          ? money(amount)
          : amount.startsWith("-")
            ? money(amount.slice(1))
            : money(`-${amount}`),
      currency: "EUR",
      description: `${posting.orderNo} ${posting.no}`,
      party: null,
      facts: [],
    });
    const total = posting.value;
    const [debit, credit] =
      posting.kind === "consumption"
        ? [WIP_ACCOUNT, STOCK_ACCOUNT]
        : posting.kind === "time"
          ? [WIP_ACCOUNT, ABSORPTION_ACCOUNT]
          : [FINISHED_ACCOUNT, WIP_ACCOUNT];
    return [
      line(debit, total),
      ...posting.lines.map((l) => line(credit, `-${l.value}`)),
    ].filter((l) => compareDecimals(l.amount, "0") !== 0);
  }

  private reverse(
    p: Payload,
    companyId: string,
    simulate: boolean,
    commandId: string,
  ): ProductionOutcome {
    const documentNo = text(p.documentNo);
    const postingDate = text(p.postingDate);
    const posting = this.postings.find(
      (x) => x.companyId === companyId && x.no === documentNo,
    );
    if (!posting)
      return refused(commandId, [
        error(
          "production.posting-not-found",
          `There is no production posting ${documentNo}.`,
          "documentNo",
          "posting-exists",
        ),
      ]);
    if (posting.reversedOn)
      return refused(commandId, [
        error(
          "production.posting-already-reversed",
          `Production posting ${documentNo} is already reversed.`,
          "documentNo",
          "posting-not-reversed",
        ),
      ]);
    if (!isDate(postingDate))
      return refused(commandId, [
        error(
          "contract.invalid-payload",
          "Enter the posting date.",
          "postingDate",
          "required",
        ),
      ]);
    if (postingDate < posting.postingDate) {
      return refused(commandId, [
        error(
          "production.reverse-before-posting",
          `The reversal date ${postingDate} is before the posting's date ${posting.postingDate}.`,
          "postingDate",
          "reverse-after-posting",
        ),
      ]);
    }
    const order = this.orders.find(
      (o) => o.companyId === companyId && o.no === posting.orderNo,
    )!;
    const ledger = this.ledgerLines(posting, -1);
    // As the server's: the reversal on the order's stream first, the posting's new version (Reversed) after it.
    const events: EventSummary[] = [
      {
        type: "production.posting-reversed",
        stream: orderStream(companyId, order.no),
        data: { documentNo, orderNo: order.no, postingDate },
      },
      {
        type: "record.saved",
        stream: postingStream(companyId, documentNo),
        data: {
          documentNo,
          orderNo: order.no,
          kind: posting.kind,
          postingDate: posting.postingDate,
          reversedOn: postingDate,
        },
      },
    ];
    return {
      result: this.result(simulate, commandId, events, ledger, []),
      events,
      entries: [{ postingDate, documentNo, description: null, lines: ledger }],
      apply: () => {
        posting.reversedOn = postingDate;
        this.applyPosting(order, posting, -1);
      },
    };
  }

  /** item.change-costing-method (PW101): GLUE to FIFO at its FIFO value, the difference on the restatement account. */
  private changeCostingMethod(
    p: Payload,
    companyId: string,
    simulate: boolean,
    commandId: string,
  ): ProductionOutcome {
    const itemNo = text(p.itemNo);
    const postingDate = text(p.postingDate);
    const to = text(p.to);
    const item = this.item(itemNo);
    if (!item)
      return refused(commandId, [
        error(
          "item.not-found",
          `There is no item ${itemNo}.`,
          "itemNo",
          "item-exists",
        ),
      ]);
    if (item.costingMethod !== "average" || to === "average")
      return refused(commandId, [
        error(
          "item.method-change-invalid",
          `${itemNo} cannot change from ${item.costingMethod} to ${to}.`,
          "to",
          "method-change",
        ),
      ]);
    if (!isDate(postingDate))
      return refused(commandId, [
        error(
          "contract.invalid-payload",
          "Enter the posting date.",
          "postingDate",
          "required",
        ),
      ]);
    const account = text(p.restatementAccount) || null;
    const difference =
      text(p.openingValue) === "fifo" &&
      account &&
      itemNo === "GLUE" &&
      postingDate === "2027-01-01"
        ? "50"
        : "0";
    const ledger: ProductionLedgerLine[] =
      difference === "0"
        ? []
        : [
            {
              account: STOCK_ACCOUNT,
              accountName: INVENTORY_ACCOUNT_NAMES[STOCK_ACCOUNT]!,
              amount: "50.00",
              currency: "EUR",
              description: `${itemNo} PLANT`,
              party: null,
              facts: [],
            },
            {
              account: account!,
              accountName: null,
              amount: "-50.00",
              currency: "EUR",
              description: `${itemNo} PLANT`,
              party: null,
              facts: [],
            },
          ];
    const events: EventSummary[] = [
      {
        type: "item.costing-method-changed",
        stream: `inventory.item/${companyId}:${itemNo}`,
        data: { itemNo, from: item.costingMethod, to, postingDate },
      },
    ];
    return {
      result: this.result(simulate, commandId, events, ledger, []),
      events,
      ...(ledger.length > 0
        ? {
            entries: [
              {
                postingDate,
                documentNo: `${itemNo}-METHOD`,
                description: null,
                lines: ledger,
              },
            ],
          }
        : {}),
      apply: () => {
        item.costingMethod = to as Item["costingMethod"];
        item.methodChangedOn = postingDate;
      },
    };
  }

  private result(
    simulate: boolean,
    commandId: string,
    events: EventSummary[],
    ledger: ProductionLedgerLine[],
    numbers: CommandResult["numbers"],
  ): CommandResult {
    const journalLines: JournalLine[] = ledger.map((l) => {
      const negative = l.amount.startsWith("-");
      return {
        account: l.account,
        ...(l.accountName ? { accountName: l.accountName } : {}),
        description: l.description,
        debit: negative ? "0.00" : money(l.amount),
        credit: negative ? money(l.amount.slice(1)) : "0.00",
        currency: l.currency,
      };
    });
    return {
      status: simulate ? "simulated" : "committed",
      commandId,
      events,
      journalLines,
      numbers,
      errors: [],
      warnings: [],
    };
  }
}

const orderStream = (companyId: string, no: string) =>
  `manufacturing.production-order/${companyId}:${no}`;
const postingStream = (companyId: string, no: string) =>
  `manufacturing.production-posting/${companyId}:${no}`;
