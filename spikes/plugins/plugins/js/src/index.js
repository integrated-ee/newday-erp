// Partner validator for sales.post-invoice, written against the Extism JS PDK.
// Same rules as ../../rust/validator/src/lib.rs; the .NET tests require identical results.
// CommonJS on purpose: extism-js compiles a single CommonJS module into QuickJS bytecode.

// Halves away from zero, like Rust's f64::round (Math.round alone rounds -12.5 to -12).
function cents(x) {
  return Math.sign(x) * Math.round(Math.abs(x) * 100);
}

function fmtEur(c) {
  const sign = c < 0 ? "-" : "";
  const whole = Math.trunc(Math.abs(c) / 100);
  const frac = Math.abs(c % 100);
  return `${sign}${whole}.${frac < 10 ? "0" : ""}${frac}`;
}

function err(code, field, rule, suggestion) {
  return { code, field, rule, suggestion: suggestion === undefined ? null : suggestion };
}

function readParty(id) {
  const { read_party } = Host.getFunctions();
  const mem = Memory.fromString(id);
  const offset = read_party(mem.offset);
  const resp = Memory.find(offset);
  const json = resp.readString();
  resp.free();
  mem.free();
  return JSON.parse(json);
}

function validate() {
  const inv = JSON.parse(Host.inputString());
  const errors = [];

  const party = readParty(inv.customerId);
  if (!party.found) {
    errors.push(err("PARTY_NOT_FOUND", "customerId", `customer ${inv.customerId} must exist`, "party.create-customer"));
  } else {
    if (party.blocked) {
      errors.push(err("PARTY_BLOCKED", "customerId", `customer ${inv.customerId} is blocked`, "party.unblock-customer"));
    }
    if (party.currency !== inv.currency) {
      errors.push(err("CURRENCY_MISMATCH", "currency", `invoice currency must be the customer currency ${party.currency}`));
    }
  }

  if (inv.dueDate < inv.invoiceDate) {
    errors.push(err("DUE_BEFORE_INVOICE", "dueDate", "due date must not be before the invoice date"));
  }

  if (inv.lines.length === 0) {
    errors.push(err("NO_LINES", "lines", "an invoice needs at least one line"));
  }

  let total = 0;
  inv.lines.forEach((l, i) => {
    if (l.quantity <= 0) {
      errors.push(err("INVALID_QUANTITY", `lines[${i}].quantity`, "quantity must be positive"));
    }
    if (l.unitPrice < 0) {
      errors.push(err("NEGATIVE_PRICE", `lines[${i}].unitPrice`, "unit price must not be negative"));
    }
    const gross = l.quantity * l.unitPrice;
    const net = gross - (gross * l.discountPct) / 100;
    const expected = cents(net);
    const actual = cents(l.amount);
    if (expected !== actual) {
      errors.push(err("AMOUNT_MISMATCH", `lines[${i}].amount`, `amount must be quantity x unit price less discount = ${fmtEur(expected)}`));
    }
    total += actual;
  });

  if (party.found) {
    const limit = cents(party.creditLimit);
    const used = cents(party.balance) + total;
    if (used > limit) {
      errors.push(err("CREDIT_LIMIT_EXCEEDED", "lines", `limit EUR ${fmtEur(limit)}, used EUR ${fmtEur(used)}`, "sales.request-credit-approval"));
    }
  }

  Host.outputString(JSON.stringify({ valid: errors.length === 0, errors }));
  return 0;
}

// Does no work: measures the fixed cost of a call with the same 2 KB input.
function noop() {
  Host.outputString(String(Host.inputString().length));
  return 0;
}

// Runaway loop reporting its counter every 1,000 iterations (see the Rust chaos plugin).
function spin() {
  const { report_progress } = Host.getFunctions();
  let i = 0;
  for (;;) {
    i++;
    if (i % 1000 === 0) {
      const mem = Memory.fromString(String(i));
      report_progress(mem.offset);
      mem.free();
    }
  }
}

// Throws: the JS equivalent of a plugin bug.
function trap() {
  throw new Error("boom");
}

// Reads the clock and the random generator. extism-js plugins need WASI, which exposes both,
// so this shows what a partner could do to break determinism.
function entropy() {
  Host.outputString(JSON.stringify({ now: Date.now(), random: Math.random() }));
  return 0;
}

module.exports = { validate, noop, spin, trap, entropy };
