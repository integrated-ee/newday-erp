// Starter TypeScript/JavaScript validator for New Day ERP (#127, #179).
// Bundle with esbuild (`npx esbuild src/index.js --bundle --platform=neutral --format=cjs --outfile=dist/bundle.js`),
// compile with `extism-js dist/bundle.js -i src/index.d.ts -o dist/raw.wasm`,
// then package with `newday-plugin pack --merge-wasi ...`.

"use strict";

const { Decimal, typedError, validationResult } = require("../../../ts/newday-plugin-sdk");

function checkDeposit(input) {
  const errors = [];
  let amount;
  try {
    amount = Decimal.parse(input && input.amount);
  } catch {
    errors.push(
      typedError("partner.bad-amount", "Amount must be a valid decimal.", {
        field: "amount",
        rule: "amount-decimal",
      }),
    );
    return validationResult(errors);
  }

  if (amount.compare(Decimal.zero()) <= 0) {
    errors.push(
      typedError("partner.non-positive-amount", "Amount must be strictly positive.", {
        field: "amount",
        rule: "amount-positive",
      }),
    );
  }

  return validationResult(errors);
}

function validate() {
  const env = JSON.parse(Host.inputString());
  Host.outputString(JSON.stringify(checkDeposit(env.input)));
  return 0;
}

module.exports = { checkDeposit, validate };
