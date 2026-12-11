export class Decimal {
  readonly mantissa: bigint;
  readonly scale: number;
  constructor(mantissa: bigint | number | string, scale: number);
  static parse(value: string | number): Decimal;
  static zero(scale?: number): Decimal;
  rescale(targetScale: number): Decimal;
  add(other: Decimal | string | number): Decimal;
  sub(other: Decimal | string | number): Decimal;
  mul(other: Decimal | string | number): Decimal;
  compare(other: Decimal | string | number): -1 | 0 | 1;
  equals(other: Decimal | string | number): boolean;
  roundHalfAway(targetScale: number): Decimal;
  toString(): string;
}

export interface PluginContext {
  tenantId: string;
  companyId: string;
  actor: { id: string; kind: string };
  correlationId?: string | null;
}

export interface TypedError {
  code: string;
  message: string;
  field?: string;
  rule?: string;
  suggestion?: string;
  suggestionReason?: string;
  args?: Record<string, string>;
}

export interface ValidationResponse {
  valid: boolean;
  errors: TypedError[];
}

export interface StreamSnapshot<T = unknown> {
  found: boolean;
  state: T | null;
}

export interface StreamVersionedSnapshot<T = unknown> {
  found: boolean;
  version: number;
  state: T | null;
}

export interface PluginHost {
  getContext(): PluginContext;
  readStream<T = unknown>(category: string, key: string, expectedType?: string | null): StreamSnapshot<T>;
  readStreamWithVersion<T = unknown>(category: string, key: string, expectedType?: string | null): StreamVersionedSnapshot<T>;
  readRecordVersion<T = unknown>(category: string, key: string, version: number, expectedType?: string | null): StreamSnapshot<T>;
}

export function typedError(
  code: string,
  message: string,
  opts?: Omit<TypedError, "code" | "message">,
): TypedError;

export function validationOk(): ValidationResponse;
export function validationResult(errors: TypedError[]): ValidationResponse;
export function partnerDecision(decision?: {
  records?: Array<{ category: string; key: string; data: Record<string, unknown> }>;
  events?: Array<{ stream: { category: string; key: string }; eventType: string; schemaVersion?: number; payload: Record<string, unknown> }>;
  errors?: TypedError[];
}): { records: unknown[]; events: unknown[]; errors: TypedError[] };

export function createExtismHost(): PluginHost;
export function createMockHost(options?: {
  tenantId?: string;
  companyId?: string;
  actor?: { id: string; kind: string };
  correlationId?: string;
  streams?: Record<string, { version?: number; state: unknown } | unknown>;
}): PluginHost;
