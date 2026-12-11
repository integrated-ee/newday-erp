import type { ApiClient } from '../api/client';
import type { RecordData, TypedError } from '../contracts/types';

const MAX_PAGES = 20;

/** Reads every page of a query (up to MAX_PAGES) following `X-Next-After` cursors (#154). */
export async function readAllPages(
  client: ApiClient,
  query: string,
  companyId: string,
  filter?: Record<string, string>,
  signal?: AbortSignal,
): Promise<Record<string, unknown>[]> {
  const rows: Record<string, unknown>[] = [];
  let after: string | undefined;
  for (let i = 0; i < MAX_PAGES; i++) {
    const page = await client.queryPage(query, companyId, filter, after, signal);
    rows.push(...page.rows);
    if (!page.nextAfter) break;
    after = page.nextAfter;
  }
  return rows;
}

/** Summary row from `production.order-list`. */
export interface ProductionOrderSummary {
  orderNo: string;
  itemNo: string;
  description: string | null;
  locationCode: string;
  status: string;
  startDate: string;
  dueDate: string | null;
  quantity: number;
  outputQuantity: number;
}

export interface OrderComponent {
  lineNo: number;
  itemNo: string;
  locationCode: string;
  expectedQuantity: number;
  consumedQuantity: number;
  openQuantity: number;
  reserved: number;
  shortage: number;
  unplanned: boolean;
}

export interface OrderOperation {
  operationNo: number;
  workCenterCode: string;
  expectedHours: number;
  actualHours: number;
  crewSize: number;
  subcontractPrice: number | null;
}

export interface OrderOutput {
  lineNo: number;
  itemNo: string;
  role: string;
  plannedQuantity: number;
  outputQuantity: number;
}

/** Parsed `production-order` record for the shop floor terminal and planning board. */
export interface ProductionOrderDetail {
  no: string;
  status: string;
  itemNo: string;
  description: string | null;
  locationCode: string;
  quantity: number;
  outputQuantity: number;
  startDate: string;
  dueDate: string | null;
  components: OrderComponent[];
  operations: OrderOperation[];
  outputs: OrderOutput[];
  warnings: TypedError[];
  canChange: boolean;
}

export interface WorkCenterInfo {
  code: string;
  name: string;
  kind: string;
  blocked: boolean;
}

export interface TimelineBar {
  order: ProductionOrderDetail;
  startCol: number;
  spanCols: number;
  clippedStart: boolean;
  clippedEnd: boolean;
  remainingHours: number;
}

export const BOARD_DAYS = 14;

function asString(v: unknown, fallback = ''): string {
  return typeof v === 'string' ? v : v === null || v === undefined ? fallback : String(v);
}

function asNullableString(v: unknown): string | null {
  return typeof v === 'string' && v.trim() !== '' ? v : null;
}

function asNumber(v: unknown, fallback = 0): number {
  if (typeof v === 'number' && Number.isFinite(v)) return v;
  if (typeof v === 'string' && v.trim() !== '') {
    const n = Number(v);
    if (Number.isFinite(n)) return n;
  }
  return fallback;
}

function asNullableNumber(v: unknown): number | null {
  if (v === null || v === undefined || v === '') return null;
  const n = asNumber(v, Number.NaN);
  return Number.isFinite(n) ? n : null;
}

function asRecordList(v: unknown): Record<string, unknown>[] {
  return Array.isArray(v) ? v.filter((x): x is Record<string, unknown> => typeof x === 'object' && x !== null) : [];
}

/** Converts a raw `production.order-list` row into a typed summary. */
export function parseOrderSummary(row: Record<string, unknown>): ProductionOrderSummary {
  return {
    orderNo: asString(row.orderNo ?? row.id),
    itemNo: asString(row.itemNo),
    description: asNullableString(row.description),
    locationCode: asString(row.locationCode),
    status: asString(row.status),
    startDate: asString(row.startDate),
    dueDate: asNullableString(row.dueDate),
    quantity: asNumber(row.quantity),
    outputQuantity: asNumber(row.outputQuantity),
  };
}

/** Converts a `production-order` record snapshot into a typed detail object. */
export function parseOrderDetail(record: RecordData): ProductionOrderDetail {
  const v = record.values;
  const components: OrderComponent[] = asRecordList(v.components).map((c) => ({
    lineNo: Math.trunc(asNumber(c.lineNo)),
    itemNo: asString(c.itemNo),
    locationCode: asString(c.locationCode),
    expectedQuantity: asNumber(c.expectedQuantity),
    consumedQuantity: asNumber(c.consumedQuantity),
    openQuantity: asNumber(c.openQuantity),
    reserved: asNumber(c.reserved),
    shortage: asNumber(c.shortage),
    unplanned: Boolean(c.unplanned),
  }));
  const operations: OrderOperation[] = asRecordList(v.operations).map((op) => ({
    operationNo: Math.trunc(asNumber(op.operationNo)),
    workCenterCode: asString(op.workCenterCode),
    expectedHours: asNumber(op.expectedHours),
    actualHours: asNumber(op.actualHours),
    crewSize: asNumber(op.crewSize, 1),
    subcontractPrice: asNullableNumber(op.subcontractPrice),
  }));
  const outputs: OrderOutput[] = asRecordList(v.outputs).map((out) => ({
    lineNo: Math.trunc(asNumber(out.lineNo)),
    itemNo: asString(out.itemNo),
    role: asString(out.role, 'main'),
    plannedQuantity: asNumber(out.plannedQuantity),
    outputQuantity: asNumber(out.outputQuantity),
  }));
  const warnings: TypedError[] = asRecordList(v.warnings).map((w) => {
    const base: TypedError = {
      code: asString(w.code),
      message: asString(w.message),
    };
    const field = asNullableString(w.field);
    if (field) base.field = field;
    const rule = asNullableString(w.rule);
    if (rule) base.rule = rule;
    if (w.args && typeof w.args === 'object' && !Array.isArray(w.args)) {
      base.args = w.args as Record<string, string>;
    }
    return base;
  });
  return {
    no: asString(v.no ?? record.id),
    status: asString(v.status),
    itemNo: asString(v.itemNo),
    description: asNullableString(v.description),
    locationCode: asString(v.locationCode),
    quantity: asNumber(v.quantity),
    outputQuantity: asNumber(v.outputQuantity),
    startDate: asString(v.startDate),
    dueDate: asNullableString(v.dueDate),
    components,
    operations,
    outputs,
    warnings,
    canChange: asString(v.canChange) === 'true' || v.status === 'draft' || v.status === 'released',
  };
}

/** Converts a `work-center.list` row into a typed work center. */
export function parseWorkCenter(row: Record<string, unknown>): WorkCenterInfo {
  const code = asString(row.code ?? row.id);
  return {
    code,
    name: asString(row.name, code),
    kind: asString(row.kind, 'internal'),
    blocked: Boolean(row.blocked),
  };
}

/** Parses an ISO date string `YYYY-MM-DD` to a UTC day number (days since Unix epoch), or null. */
export function isoToDayNumber(iso: string): number | null {
  const m = /^(\d{4})-(\d{2})-(\d{2})$/.exec(iso);
  if (!m) return null;
  const year = Number(m[1]);
  const month = Number(m[2]);
  const day = Number(m[3]);
  const utc = Date.UTC(year, month - 1, day);
  const check = new Date(utc);
  if (check.getUTCFullYear() !== year || check.getUTCMonth() !== month - 1 || check.getUTCDate() !== day) return null;
  return Math.floor(utc / 86_400_000);
}

/** Converts a UTC day number back into an ISO date `YYYY-MM-DD`. */
export function dayNumberToIso(dayNumber: number): string {
  const d = new Date(dayNumber * 86_400_000);
  const y = String(d.getUTCFullYear()).padStart(4, '0');
  const m = String(d.getUTCMonth() + 1).padStart(2, '0');
  const day = String(d.getUTCDate()).padStart(2, '0');
  return `${y}-${m}-${day}`;
}

/** Shifts an ISO date `YYYY-MM-DD` by `deltaDays` days. Returns original text if unparseable. */
export function shiftIsoDate(iso: string, deltaDays: number): string {
  const n = isoToDayNumber(iso);
  return n === null ? iso : dayNumberToIso(n + deltaDays);
}

/** Builds an array of `count` consecutive ISO dates starting at `startIso`. */
export function buildTimelineDays(startIso: string, count = BOARD_DAYS): string[] {
  const start = isoToDayNumber(startIso);
  if (start === null) return [];
  return Array.from({ length: count }, (_, i) => dayNumberToIso(start + i));
}

/** Remaining hours on an operation, clamped at 0 and rounded to 2 decimals for display. */
export function operationRemainingHours(op: OrderOperation): number {
  return Math.max(0, Math.round((op.expectedHours - op.actualHours) * 100) / 100);
}

/** Formats a decimal cleanly without ugly trailing zeros (e.g. `2.5`, `10`). */
export function formatQty(n: number): string {
  if (!Number.isFinite(n)) return '0';
  const rounded = Math.round(n * 1_000_000) / 1_000_000;
  return String(rounded);
}

/** Computes a bar's column placement within `[windowStartIso, windowStartIso + days - 1]`, or null if outside window. */
export function placeOrderOnTimeline(
  order: ProductionOrderDetail,
  windowStartIso: string,
  days = BOARD_DAYS,
  remainingHours = 0,
): TimelineBar | null {
  const winStart = isoToDayNumber(windowStartIso);
  const orderStart = isoToDayNumber(order.startDate);
  if (winStart === null || orderStart === null) return null;
  const rawEnd = order.dueDate ? isoToDayNumber(order.dueDate) : null;
  const orderEnd = rawEnd !== null && rawEnd >= orderStart ? rawEnd : orderStart;
  const winEnd = winStart + days - 1;
  if (orderEnd < winStart || orderStart > winEnd) return null;
  const clampedStart = Math.max(orderStart, winStart);
  const clampedEnd = Math.min(orderEnd, winEnd);
  return {
    order,
    startCol: clampedStart - winStart,
    spanCols: clampedEnd - clampedStart + 1,
    clippedStart: orderStart < winStart,
    clippedEnd: orderEnd > winEnd,
    remainingHours,
  };
}

/** Generates a fresh UUID for a command submission. */
export function newCommandId(): string {
  if (typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function') {
    return crypto.randomUUID();
  }
  return 'xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx'.replace(/[xy]/g, (c) => {
    const r = Math.floor(Math.random() * 16);
    return (c === 'x' ? r : (r & 0x3) | 0x8).toString(16);
  });
}

/** Parses comma/whitespace/newline separated serial numbers, omitting blanks. */
export function parseSerials(input: string): string[] {
  return input
    .split(/[\s,;]+/)
    .map((s) => s.trim())
    .filter((s) => s.length > 0);
}

/** Extracts the posted document number (e.g. `MP-4`) from a committed command result, if any. */
export function postedDocumentNo(numbers: { number: string }[] | undefined): string {
  return numbers?.[0]?.number ?? '';
}
