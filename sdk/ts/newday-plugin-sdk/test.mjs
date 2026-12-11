import assert from "node:assert/strict";
import sdk from "./index.js";

const { Decimal, typedError, validationOk, validationResult, partnerDecision, createMockHost } = sdk;

// Exact decimal arithmetic & half-away-from-zero rounding
assert.equal(Decimal.parse("1.005").roundHalfAway(2).toString(), "1.01");
assert.equal(Decimal.parse("-1.005").roundHalfAway(2).toString(), "-1.01");
assert.equal(Decimal.parse("0.1").add("0.2").toString(), "0.3");
assert.equal(Decimal.parse("3").mul("19.99").roundHalfAway(2).toString(), "59.97");
assert.equal(Decimal.parse("59.970").equals("59.97"), true);
assert.equal(Decimal.parse("10.00").sub("12.50").toString(), "-2.50");

// Parity with Rust Decimal::parse & JS scientific notation numbers
assert.equal(Decimal.parse(".5").toString(), "0.5");
assert.equal(Decimal.parse("1.").toString(), "1");
assert.equal(Decimal.parse(0.0000001).toString(), "0.0000001");
assert.equal(Decimal.parse("1.5e3").toString(), "1500");
assert.throws(() => Decimal.parse("1,000.00"));
assert.throws(() => Decimal.parse("abc"));
assert.throws(() => Decimal.parse("."));
assert.throws(() => Decimal.parse(Number.NaN));
assert.throws(() => Decimal.parse(Number.POSITIVE_INFINITY));
assert.throws(() => Decimal.parse(null));

// Validation & partner decision helpers
assert.deepEqual(validationOk(), { valid: true, errors: [] });
const err = typedError("acme.too-large", "Exceeds limit", { field: "amount", rule: "max-amount" });
const res = validationResult([err]);
assert.equal(res.valid, false);
assert.equal(res.errors.length, 1);

const dec = partnerDecision({
  records: [{ category: "acme.item", key: "c1:1", data: { id: "1" } }],
  events: [{ stream: { category: "acme.log", key: "c1:1" }, eventType: "acme.created", schemaVersion: 1, payload: { id: "1" } }],
});
assert.equal(dec.records.length, 1);
assert.equal(dec.events.length, 1);
assert.deepEqual(dec.errors, []);

// Mock host unit test covering getContext, readStream, readStreamWithVersion, readRecordVersion
const host = createMockHost({
  companyId: "co-1",
  streams: {
    "toy.account/A1": { version: 4, state: { balance: "100.00" } },
    "toy.account/A1@1": { balance: "25.00" },
    "domain.doc/D1": { id: "D1", version: 7, state: "approved" },
  },
});

const ctx = host.getContext();
assert.equal(ctx.companyId, "co-1");
assert.equal(ctx.actor.kind, "person");

const plain = host.readStream("toy.account", "A1");
assert.equal(plain.found, true);
assert.equal(plain.state.balance, "100.00");

const snap = host.readStreamWithVersion("toy.account", "A1");
assert.equal(snap.found, true);
assert.equal(snap.version, 4);
assert.equal(Decimal.parse(snap.state.balance).equals("100"), true);

const hist = host.readRecordVersion("toy.account", "A1", 1);
assert.equal(hist.found, true);
assert.equal(hist.state.balance, "25.00");

// Raw domain state containing both 'version' and 'state' alongside other fields is NOT misidentified as wrapper
const rawDoc = host.readStream("domain.doc", "D1");
assert.equal(rawDoc.found, true);
assert.deepEqual(rawDoc.state, { id: "D1", version: 7, state: "approved" });

assert.equal(host.readStream("toy.account", "MISSING").found, false);
assert.equal(host.readRecordVersion("toy.account", "A1", 99).found, false);

console.log("@newdayerp/plugin-sdk tests passed!");
