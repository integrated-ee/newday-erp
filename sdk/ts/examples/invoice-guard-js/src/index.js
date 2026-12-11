// Sample JavaScript/TypeScript validator for New Day ERP (#179, deterministic WASI layer).
// Compiles via `extism-js` and merges with `sdk/wasi/deterministic_wasi.wasm` so the final binary
// runs with WASI off and deterministic clock/random values supplied by the command.

function readHostJson(fn, payload) {
  const mem = Memory.fromString(JSON.stringify(payload));
  const outOffset = fn(mem.offset);
  const outMem = Memory.find(outOffset);
  const text = outMem.readString();
  outMem.free();
  mem.free();
  return JSON.parse(text);
}

function getContext() {
  const { get_context } = Host.getFunctions();
  const outOffset = get_context();
  const outMem = Memory.find(outOffset);
  const text = outMem.readString();
  outMem.free();
  return JSON.parse(text);
}

function validate_deposit() {
  const env = JSON.parse(Host.inputString());
  const { read_stream } = Host.getFunctions();
  const errors = [];

  const accountNo = env.input.accountNo;
  const amount = Number(env.input.amount);
  const ctx = getContext();

  const acct = readHostJson(read_stream, {
    category: "toy.account",
    key: accountNo,
    version: null,
  });

  if (!acct.found) {
    errors.push({
      code: "js-guard.account-missing",
      message: `Account ${accountNo} not found for company ${ctx.companyId}.`,
      field: "accountNo",
      rule: "account-exists",
      args: { accountNo },
    });
  } else if (acct.state && acct.state.frozen) {
    errors.push({
      code: "js-guard.account-frozen",
      message: `Account ${accountNo} is frozen.`,
      field: "accountNo",
      rule: "account-not-frozen",
      args: { accountNo },
    });
  }

  if (amount > 50000) {
    errors.push({
      code: "js-guard.amount-limit",
      message: `Deposit ${amount} exceeds JS guard limit of 50000 on ${new Date(Date.now()).toISOString().slice(0, 10)}.`,
      field: "amount",
      rule: "max-deposit-amount",
      args: { limit: "50000", date: new Date(Date.now()).toISOString().slice(0, 10) },
    });
  }

  Host.outputString(JSON.stringify({ valid: errors.length === 0, errors }));
  return 0;
}

function probe_determinism() {
  const nowMs = Date.now();
  const iso = new Date(nowMs).toISOString();
  const r1 = Math.random();
  const r2 = Math.random();
  // Verify console.log (fd_write to stdout) does not crash or leak to host
  console.log("deterministic-wasi-probe");
  Host.outputString(JSON.stringify({ nowMs, iso, r1, r2 }));
  return 0;
}

function spin() {
  const { report_progress } = Host.getFunctions();
  let i = 0;
  for (;;) {
    i++;
    if (i % 500 === 0) {
      const mem = Memory.fromString(String(i));
      report_progress(mem.offset);
      mem.free();
    }
  }
}

module.exports = { validate_deposit, probe_determinism, spin };
