import assert from "node:assert/strict";
import plugin from "./src/index.js";

const { checkDeposit } = plugin;

assert.equal(checkDeposit({ amount: "100.50" }).valid, true);
assert.equal(checkDeposit({ amount: "0.00" }).valid, false);
assert.equal(checkDeposit({ amount: "0.00" }).errors[0].code, "partner.non-positive-amount");
assert.equal(checkDeposit({ amount: "-5" }).valid, false);
assert.equal(checkDeposit({ amount: "abc" }).valid, false);
assert.equal(checkDeposit({ amount: "abc" }).errors[0].code, "partner.bad-amount");
assert.equal(checkDeposit({}).valid, false);

console.log("ts-validator template tests passed!");
