// TypeScript/JavaScript partner plugin kit for New Day ERP (#127).
// Licensed under AGPL-3.0-only with Section 7 additional permission for Wasm plugins (#683).
// CommonJS format so plugins can bundle directly with extism-js (QuickJS) or test natively in Node.

"use strict";

/**
 * Exact arbitrary-precision decimal arithmetic backed by BigInt (never IEEE-754 binary float).
 * Matches New Day ERP's invariant string money/decimal contract across the Wasm boundary.
 */
class Decimal {
  constructor(mantissa, scale) {
    this.mantissa = BigInt(mantissa);
    this.scale = scale;
  }

  static parse(value) {
    if (typeof value === "number") {
      if (!Number.isFinite(value)) {
        throw new Error(`Invalid decimal number '${value}'.`);
      }
    } else if (typeof value !== "string" && typeof value !== "bigint") {
      throw new Error(`Invalid decimal value '${value}'.`);
    }
    const raw = String(value).trim();
    const m = /^([+-]?)(?:(\d+)(?:\.(\d*))?|\.(\d+))(?:[eE]([+-]?\d+))?$/.exec(raw);
    if (!m) {
      throw new Error(`Invalid decimal string '${value}'.`);
    }
    const negative = m[1] === "-";
    const intPart = m[2] ?? "";
    const fracPart = m[3] ?? m[4] ?? "";
    const exp = m[5] !== undefined ? Number.parseInt(m[5], 10) : 0;
    if (!Number.isSafeInteger(exp) || Math.abs(exp) > 1000) {
      throw new Error(`Decimal exponent out of range in '${value}'.`);
    }
    const digits = `${intPart}${fracPart}`;
    let mag = BigInt(digits);
    let scale = fracPart.length - exp;
    if (scale < 0) {
      mag *= 10n ** BigInt(-scale);
      scale = 0;
    }
    return new Decimal(negative ? -mag : mag, scale);
  }

  static zero(scale = 0) {
    return new Decimal(0n, scale);
  }

  rescale(targetScale) {
    if (targetScale < 0) throw new Error("Scale cannot be negative.");
    if (targetScale === this.scale) return this;
    if (targetScale > this.scale) {
      const factor = 10n ** BigInt(targetScale - this.scale);
      return new Decimal(this.mantissa * factor, targetScale);
    }
    return this.roundHalfAway(targetScale);
  }

  add(other) {
    const o = other instanceof Decimal ? other : Decimal.parse(other);
    const scale = Math.max(this.scale, o.scale);
    return new Decimal(this.rescale(scale).mantissa + o.rescale(scale).mantissa, scale);
  }

  sub(other) {
    const o = other instanceof Decimal ? other : Decimal.parse(other);
    const scale = Math.max(this.scale, o.scale);
    return new Decimal(this.rescale(scale).mantissa - o.rescale(scale).mantissa, scale);
  }

  mul(other) {
    const o = other instanceof Decimal ? other : Decimal.parse(other);
    return new Decimal(this.mantissa * o.mantissa, this.scale + o.scale);
  }

  compare(other) {
    const o = other instanceof Decimal ? other : Decimal.parse(other);
    const scale = Math.max(this.scale, o.scale);
    const a = this.rescale(scale).mantissa;
    const b = o.rescale(scale).mantissa;
    return a < b ? -1 : a > b ? 1 : 0;
  }

  equals(other) {
    return this.compare(other) === 0;
  }

  roundHalfAway(targetScale) {
    if (targetScale < 0) throw new Error("Scale cannot be negative.");
    if (targetScale >= this.scale) return this.rescale(targetScale);
    const drop = BigInt(this.scale - targetScale);
    const divisor = 10n ** drop;
    const negative = this.mantissa < 0n;
    const abs = negative ? -this.mantissa : this.mantissa;
    let q = abs / divisor;
    const r = abs % divisor;
    if (r * 2n >= divisor) {
      q += 1n;
    }
    return new Decimal(negative ? -q : q, targetScale);
  }

  toString() {
    const negative = this.mantissa < 0n;
    const abs = (negative ? -this.mantissa : this.mantissa).toString();
    const sign = negative ? "-" : "";
    if (this.scale === 0) return `${sign}${abs}`;
    if (abs.length <= this.scale) {
      return `${sign}0.${"0".repeat(this.scale - abs.length)}${abs}`;
    }
    const split = abs.length - this.scale;
    return `${sign}${abs.slice(0, split)}.${abs.slice(split)}`;
  }
}

function typedError(code, message, opts = {}) {
  const err = { code, message };
  if (opts.field) err.field = opts.field;
  if (opts.rule) err.rule = opts.rule;
  if (opts.suggestion) err.suggestion = opts.suggestion;
  if (opts.suggestionReason) err.suggestionReason = opts.suggestionReason;
  if (opts.args) err.args = opts.args;
  return err;
}

function validationOk() {
  return { valid: true, errors: [] };
}

function validationResult(errors) {
  return { valid: errors.length === 0, errors };
}

function partnerDecision({ records = [], events = [], errors = [] } = {}) {
  return { records, events, errors };
}

/** Wraps Extism host functions when running inside QuickJS / extism-js. */
function createExtismHost() {
  const fns = Host.getFunctions();
  function callJson(fn, payload) {
    const mem = Memory.fromString(JSON.stringify(payload));
    const offset = fn(mem.offset);
    const out = Memory.find(offset);
    const text = out.readString();
    out.free();
    mem.free();
    return JSON.parse(text);
  }
  return {
    getContext() {
      const offset = fns.get_context();
      const out = Memory.find(offset);
      const text = out.readString();
      out.free();
      return JSON.parse(text);
    },
    readStream(category, key, expectedType = null) {
      return callJson(fns.read_stream, { category, key, expectedType });
    },
    readStreamWithVersion(category, key, expectedType = null) {
      return callJson(fns.read_stream_with_version, { category, key, expectedType });
    },
    readRecordVersion(category, key, version, expectedType = null) {
      return callJson(fns.read_record_version, { category, key, version, expectedType });
    },
  };
}

/** Local in-memory mock host for Node/Vitest partner unit tests (no Wasm runtime required). */
function createMockHost(options = {}) {
  const context = {
    tenantId: options.tenantId || "00000000-0000-0000-0000-0000000000a1",
    companyId: options.companyId || "00000000-0000-0000-0000-0000000000c1",
    actor: options.actor || { id: "test-user", kind: "person" },
    correlationId: options.correlationId || "00000000-0000-0000-0000-000000000001",
  };
  const streams = new Map();
  if (options.streams) {
    for (const [fullKey, entry] of Object.entries(options.streams)) {
      const isWrapper =
        entry !== null &&
        typeof entry === "object" &&
        !Array.isArray(entry) &&
        "state" in entry &&
        typeof entry.version === "number" &&
        Object.keys(entry).every((k) => k === "version" || k === "state");
      streams.set(fullKey, {
        version: isWrapper ? entry.version : 1,
        state: isWrapper ? entry.state : entry,
      });
    }
  }
  return {
    getContext() {
      return { ...context };
    },
    readStream(category, key) {
      const hit = streams.get(`${category}/${key}`);
      return hit ? { found: true, state: structuredClone(hit.state) } : { found: false, state: null };
    },
    readStreamWithVersion(category, key) {
      const hit = streams.get(`${category}/${key}`);
      return hit
        ? { found: true, version: hit.version, state: structuredClone(hit.state) }
        : { found: false, version: 0, state: null };
    },
    readRecordVersion(category, key, version) {
      const hit = streams.get(`${category}/${key}@${version}`);
      return hit ? { found: true, state: structuredClone(hit.state) } : { found: false, state: null };
    },
  };
}

module.exports = {
  Decimal,
  typedError,
  validationOk,
  validationResult,
  partnerDecision,
  createExtismHost,
  createMockHost,
};
