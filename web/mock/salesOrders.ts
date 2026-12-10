// The sales orders mock (spec price-rules PR55, PR56, #549): canned answers of the server's wire shape, not the Orders
// module. PR10's world: Demo OÜ has sales.price bound to the toy provider toy.list-price ("Toy list price"), which lists
// WIDGET at 20.00 EUR. OR100's SO-1 (WIDGET 8 × 20.00, no marker) and PR10's SO-2 (WIDGET 8 × 20.000000, priced by
// toy.list-price) are seeded; sales.create-order simulates and creates orders, a line without a price getting the list
// price and the marker as the server's defaulter gives them.
import type { CommandResult, EventSummary, TypedError } from "../src/contracts/types.ts";

type Payload = Record<string, unknown>;
type Row = Record<string, unknown>;

export interface SalesOutcome {
  result: CommandResult;
  apply?: () => void;
  events?: EventSummary[];
}

const COMPANY = "demo";
/** The customer C1 of the price-rules spec, as its lookup offers it. */
export const C1_ID = "c1000000-0000-4000-8000-000000000001";
/** The toy provider PR10 binds; the metadata lists it under sales.price. */
export const TOY_LIST_PRICE = { name: "toy.list-price", module: "toy", labels: { en: "Toy list price", et: "Toy list price" } };
/** The toy provider's list: item → price in EUR. */
const LIST_PRICES: Record<string, string> = { WIDGET: "20.000000" };
const ITEMS = [{ id: "WIDGET", label: "WIDGET", detail: "Widget" }];
const LOCATIONS = [{ id: "MAIN", label: "MAIN", detail: "Main warehouse" }];
const CUSTOMERS = [{ id: C1_ID, label: "C1", detail: null }];

interface OrderLine {
  lineNo: number;
  itemNo: string;
  locationCode: string;
  description: string | null;
  quantity: string;
  unitPrice: string;
  amount: string;
  priceRule: string | null;
}

interface SalesOrder {
  companyId: string;
  no: string;
  customerId: string;
  orderDate: string;
  currency: string;
  locationCode: string;
  lines: OrderLine[];
}

const text = (value: unknown): string => (typeof value === "string" ? value : typeof value === "number" ? String(value) : "");
const error = (code: string, message: string, field: string | null, rule: string): TypedError => ({ code, message, field, rule, suggestion: null });

/**
 * quantity × price at two decimals (the mock's EUR precision). Float arithmetic: the mock is not authoritative for
 * amounts or rounding; the server computes them with decimals.
 */
function amountOf(quantity: string, price: string): string {
  const cents = Math.round(Number(quantity) * Number(price) * 100);
  return (cents / 100).toFixed(2);
}

function seedOrders(): SalesOrder[] {
  const line = (unitPrice: string, priceRule: string | null): OrderLine => ({
    lineNo: 1,
    itemNo: "WIDGET",
    locationCode: "MAIN",
    description: "Widget",
    quantity: "8",
    unitPrice,
    amount: amountOf("8", unitPrice),
    priceRule,
  });
  return [
    { companyId: COMPANY, no: "SO-1", customerId: C1_ID, orderDate: "2026-11-20", currency: "EUR", locationCode: "MAIN", lines: [line("20.00", null)] },
    { companyId: COMPANY, no: "SO-2", customerId: C1_ID, orderDate: "2026-11-21", currency: "EUR", locationCode: "MAIN", lines: [line("20.000000", TOY_LIST_PRICE.name)] },
  ];
}

const netTotal = (order: SalesOrder) => order.lines.reduce((sum, l) => sum + Math.round(Number(l.amount) * 100), 0) / 100;

export class SalesOrdersMock {
  private orders: SalesOrder[] = seedOrders();

  reset(): void {
    this.orders = seedOrders();
  }

  /** The rows of a sales order query, or null when the query is not one of these. */
  rows(query: string, companyId: string, params: URLSearchParams): { rows: Row[]; params: URLSearchParams } | null {
    switch (query) {
      case "sales.order-list":
        return {
          rows: this.orders
            .filter((o) => o.companyId === companyId)
            .map((o) => ({
              id: o.no,
              no: o.no,
              orderDate: o.orderDate,
              customerName: "C1",
              currency: o.currency,
              netTotal: netTotal(o).toFixed(2),
              status: "draft",
              shipmentStatus: "none",
              invoiceStatus: "none",
              changedSinceRelease: false,
              customerId: o.customerId,
              itemNo: o.lines[0]?.itemNo ?? null,
            })),
          params,
        };
      // The record's related lists: nothing shipped yet.
      case "sales.shipment-list":
      case "sales.shipped-not-invoiced":
        return { rows: [], params: new URLSearchParams() };
      default:
        return null;
    }
  }

  /** The record sales-order, null when there is no such order, undefined when the entity is not a sales order. */
  record(entity: string, id: string, companyId: string): { id: string; entity: string; stream: string; version: number; values: Row } | null | undefined {
    if (entity !== "sales-order") return undefined;
    const order = this.orders.find((o) => o.companyId === companyId && o.no === id);
    if (!order) return null;
    return {
      id: order.no,
      entity,
      stream: `sales-order/${companyId}:${order.no}`,
      version: 1,
      values: {
        no: order.no,
        customerId: { id: order.customerId, label: "C1" },
        orderDate: order.orderDate,
        currency: order.currency,
        locationCode: order.locationCode,
        requestedDate: null,
        customerReference: null,
        status: "draft",
        version: 1,
        releasedVersion: null,
        changedSinceRelease: false,
        netTotal: netTotal(order).toFixed(2),
        shipmentStatus: "none",
        invoiceStatus: "none",
        lines: order.lines.map((l) => ({
          ...l,
          taxCategory: null,
          dimensions: [],
          shipped: "0",
          returned: "0",
          invoiced: "0",
          outstanding: l.quantity,
          closedQuantity: "0",
          shipmentStatus: "none",
        })),
        shipments: [],
        invoices: [],
        versions: [],
        cancellable: true,
      },
    };
  }

  /**
   * The lookup options of an entity these orders add (C1, MAIN, WIDGET) matching the typed text, or [] for any other
   * entity. Offered only once something is typed, so the other pickers' full lists stay as they were.
   */
  lookup(entity: string, q: string): { id: string; label: string; detail: string | null }[] {
    if (q === "") return [];
    const options = entity === "customer" ? CUSTOMERS : entity === "location" ? LOCATIONS : entity === "item" ? ITEMS : [];
    return options.filter((o) => o.id.toLowerCase().startsWith(q) || o.label.toLowerCase().includes(q) || (o.detail ?? "").toLowerCase().includes(q));
  }

  /** A sales order command, or null when the command is not one this mock answers. */
  run(name: string, p: Payload, companyId: string, simulate: boolean): SalesOutcome | null {
    if (name !== "sales.create-order") return null;
    const commandId = text(p.commandId);
    const refused = (errors: TypedError[]): SalesOutcome => ({ result: { status: "refused", commandId, events: [], journalLines: [], numbers: [], errors, warnings: [] } });
    const errors: TypedError[] = [];
    if (!text(p.customerId)) errors.push(error("customer.not-found", "Enter the customer.", "customerId", "customer-exists"));
    if (!text(p.locationCode)) errors.push(error("location.not-found", "Enter the location.", "locationCode", "location-exists"));
    const sent = Array.isArray(p.lines) ? (p.lines as Row[]) : [];
    if (sent.length === 0) errors.push(error("sales.order-lines-required", "Add at least one line.", "lines", "lines-required"));
    const locationCode = text(p.locationCode);
    // The defaulter (price-rules decision 9): an explicit price wins and carries no marker; a missing one takes the bound
    // rule's price and its marker; a rule that gives none leaves the line to the typed refusal.
    const lines: OrderLine[] = sent.map((line, i) => {
      const itemNo = text(line.itemNo);
      const quantity = text(line.quantity);
      const given = text(line.unitPrice);
      const listed = LIST_PRICES[itemNo];
      const unitPrice = given !== "" ? given : listed ?? "";
      if (unitPrice === "") {
        errors.push(
          error("sales.order-unit-price-required", `Give a unit price for ${itemNo}: the price rule ${TOY_LIST_PRICE.name} gave none.`, `lines[${i}].unitPrice`, "order-unit-price-given"),
        );
      }
      return {
        lineNo: i + 1,
        itemNo,
        locationCode: text(line.locationCode) || locationCode,
        description: text(line.description) || null,
        quantity,
        unitPrice,
        amount: unitPrice === "" ? "0.00" : amountOf(quantity, unitPrice),
        priceRule: given !== "" ? null : TOY_LIST_PRICE.name,
      };
    });
    if (errors.length > 0) return refused(errors);
    const drawn = this.orders.filter((o) => o.companyId === companyId).map((o) => Number(o.no.slice(3)));
    const no = `SO-${Math.max(0, ...drawn) + 1}`;
    const order: SalesOrder = { companyId, no, customerId: text(p.customerId), orderDate: text(p.orderDate), currency: text(p.currency) || "EUR", locationCode, lines };
    const event: EventSummary = {
      type: "sales.order-created",
      stream: `sales-order/${companyId}:${no}`,
      data: { no, customerId: order.customerId, orderDate: order.orderDate, currency: order.currency, locationCode, lines: lines.map((l) => ({ ...l, taxCategory: null, dimensions: [] })) },
    };
    return {
      result: { status: simulate ? "simulated" : "committed", commandId, events: [event], journalLines: [], numbers: [{ series: "SO", number: no, preview: simulate }], errors: [], warnings: [] },
      events: [event],
      apply: () => {
        this.orders.push(order);
      },
    };
  }
}
