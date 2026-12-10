# Kernel spike Q6/Q7: Extism from .NET, and CEL vs JsonLogic

Issue #20. Plan: [`kernel-spike.md`](../kernel-spike.md) (Q6, Q7, targets). Code: [`spikes/plugins/`](../../../spikes/plugins/).

## Decisions in short

| Question | Answer |
| --- | --- |
| **Q6: does Extism stay?** | **Yes.** With fuel, memory and timeout limits on, p95 per call is 7–26 µs (Rust) and 9–100 µs (JS) on a reused instance, far under the 1 ms target. Fuel, memory, timeout and cancellation are all enforced from .NET, and every failure we tried comes back as a typed error with the host still running. Three gaps need decisions (below): **JS plugins cannot run with WASI off**, a **fresh instance per call** (needed for strict determinism) costs 0.13–0.23 ms for Rust but 1.0–2.0 ms for JS, and **errors arrive as text only**. |
| **Q7: CEL or JsonLogic?** | **CEL (Cel.NET).** It is the only option with a real type checker: it refuses unknown fields, type mismatches and non-boolean conditions against the generated schema before a policy is used. JsonLogic has no checker, so a misspelt field makes an approval policy **silently never fire**. CEL is also easier to read. Cel.NET is a one-maintainer port, so we keep it behind our own interface and pin it. |

## Setup

| Item | Version |
| --- | --- |
| Machines | Windows 11 Pro, 16 logical CPUs (dev laptop); Ubuntu 24.04 in Docker on the same machine (`mcr.microsoft.com/dotnet/sdk:10.0`) |
| .NET | 10.0.301 SDK (runtime 10.0.9 Windows, 10.0.14 Linux) |
| Extism host | `Extism.Sdk` 1.10.0 + `Extism.runtime.all` 1.13.0 (native runtime 1.13.0) |
| Rust plugin | Rust stable, `wasm32-unknown-unknown`, `extism-pdk` 1.4.1, release with LTO, `opt-level = "s"` |
| JS plugin | `extism-js` 1.7.0 release (reports 1.6.1), binaryen 133. Plain JavaScript with a `.d.ts` for the exports and host functions, not compiled TypeScript; TypeScript would go through a bundler (esbuild) to the same CommonJS input |
| Policy | `Cel.NET` 2.3.1, `JsonLogic` 5.5.0 (json-everything) |

Toolchains: none were installed. Rust was installed per user with `rustup` (GNU host toolchain,
because the machine has no Visual Studio linker) and `extism-js` and binaryen were downloaded from
their GitHub releases into `~/.local/wasm-tools` with checksums verified. Nothing needed admin
rights or changed the system `PATH`. The built plugins are committed in `spikes/plugins/wasm/`
(with a narrow `.gitignore` exception and `*.wasm binary` in `.gitattributes`), so CI and
`dotnet test` need only the .NET SDK. 110 tests pass on Windows and in the Linux container.

The command is `sales.post-invoice` as JSON: 6 lines with dimensions, two addresses and notes,
2,057 bytes. Both validators apply the same rules (customer exists and is not blocked, currency,
due date, lines, quantities, amounts, credit limit), read the customer through one host function,
`read_party(id)`, and return `{valid, errors: [{code, field, rule, suggestion}]}`. The tests require
both plugins to return identical results for 10 scenarios.

## Q6. Extism from .NET

### Call cost against the target (under 1 ms p95)

"Reuse" keeps one plugin instance and calls it again; "fresh" creates a new instance from the
compiled module for every call, so no plugin state survives between commands. `noop` returns the
input length (the fixed cost of a call with the same 2 KB input); `validate` does the full
validation including one host-function read. Every row runs with the default limits on (50 M
fuel, 2 s timeout, 16 MiB memory). One thread, after warm-up; the Linux runs are Docker on the
same laptop.

| Plugin, mode, export | Windows p50 / p95 / p99 µs | Linux p50 / p95 / p99 µs | Linux calls/s | Target (p95 < 1 ms) |
| --- | --- | --- | --- | --- |
| Rust, reuse, noop | 5.6 / 7.1 / 9.6 | 4.6 / 8.1 / 10.9 | 185,023 | met |
| Rust, reuse, validate | 15.9 / **20.5** / 28.6 | 15.8 / **26.3** / 49.5 | 55,737 | met |
| Rust, fresh, noop | 147 / 191 / 236 | 86 / 115 / 204 | 10,840 | met |
| Rust, fresh, validate | 161 / **228** / 312 | 97 / **134** / 281 | 9,467 | met |
| JS, reuse, noop | 9.1 / 11.4 / 19.2 | 7.1 / 9.3 / 14.2 | 130,268 | met |
| JS, reuse, validate | 83 / **100** / 145 | 78 / **100** / 114 | 12,293 | met |
| JS, fresh, noop | 1,577 / 1,738 / 1,981 | 413 / 499 / 584 | 2,366 | met on Linux only |
| JS, fresh, validate | 1,703 / **1,962** / 2,284 | 881 / **1,028** / 1,176 | 1,108 | **missed** |

Throughput with 16 threads (one host per thread, validate, 3 s, limits on): Rust reuse 640,000
calls/s, JS reuse 103,000 calls/s on Linux. Fresh instances do not scale with threads (Rust about
8,000 calls/s on 16 threads, less than one thread alone), so instantiation is serialized somewhere
inside the runtime. Not investigated further.

### Limits and failures

| Check | Result | Test |
| --- | --- | --- |
| Fuel stops a runaway loop | Yes. Rust with 1 M fuel stops after exactly 52,000 iterations, JS with 5 M fuel after exactly 8,000, on 5 runs out of 5 and **on both Windows and Linux**. Typed `PLUGIN_FUEL_EXHAUSTED` | `LimitTests.Fuel_stops_a_runaway_loop_at_the_same_point_every_time` |
| Fuel is proportional | Twice the fuel runs the loop twice as far (within 10%) | `More_fuel_lets_the_loop_run_proportionally_further` |
| Fuel cost of a real call is fixed | On a fresh instance one validate costs exactly 98,569 instructions (Rust) and 815,628 (JS), the same on Windows and Linux; one less fails | `A_validator_needs_a_fixed_amount_of_fuel_on_every_platform` |
| Fuel on a reused instance | Enforced (98,568 fails the first call) and refilled before every call (a two-call budget passes 50 calls in a row). But the cost depends on the instance's history: the exact budget that passes the first call fails the second | `Fuel_is_enforced_on_a_reused_instance`, `Fuel_is_refilled_...`, `Known_gap_on_a_reused_instance_the_fuel_a_call_needs_depends_on_earlier_calls` |
| Memory limit | Enforced through `MemoryOptions.MaxPages` (64 KiB pages): an 8 MiB allocation under a 4 MiB cap fails with `PLUGIN_MEMORY_LIMIT`. For JS we only showed that QuickJS cannot start under 1.25 MiB, not a running JS plugin hitting the cap | `Memory_limit_refuses_...`, `Memory_limit_applies_to_the_js_runtime_too` |
| Wall-time limit | Enforced through `Manifest.Timeout`: a loop with no fuel limit stops at 200 ms with `PLUGIN_TIMEOUT` | `Timeout_stops_a_loop_that_burns_no_fuel_budget` |
| Cancellation | A `CancellationToken` stops a running plugin with `PLUGIN_CANCELLED` (the runtime reports it like a timeout; the host tells them apart by the token) | `Cancellation_stops_a_running_plugin` |
| Trap | WebAssembly `unreachable` returns `PLUGIN_TRAP`; 1,000 traps in a row leave the host and other plugins working, and the host replaces a reused instance after a trap (a global counter starts again at 1) | `FailureTests.A_trap_is_a_typed_error`, `A_thousand_traps_...` |
| Plugin error, JS exception, bad or inconsistent output, missing export, call after dispose | Typed (`PLUGIN_FAILED`, `PLUGIN_INVALID_OUTPUT`) with the plugin's message; no exception escapes `Call` | `FailureTests` |
| Host function throws | Would cross the native boundary and kill the process, so our wrapper catches everything, returns a sentinel and fails the call with `PLUGIN_HOST_FUNCTION_FAILED` | `A_host_function_that_throws_fails_the_call_without_crashing_the_process` |
| Read set | Every `read_party` call is recorded per call, with the version read (also for a missing party, and separately per call on a reused instance) | `HostFunctionTests` |

### Gaps and surprises

1. **JS plugins need WASI.** `extism-js` output imports 12 `wasi_snapshot_preview1` functions
   (`random_get`, `clock_time_get`, `fd_write`, ...) and does not load with WASI off. With WASI on,
   the plugin reads the real wall clock (`Date.now()`, `Js_plugin_with_wasi_on_sees_the_real_clock`),
   which breaks deterministic simulate and replay. Random numbers come through `random_get` too (in
   one manual run two fresh instances returned the same `Math.random()`; we did not test it further).
   Rust plugins import only Extism's own functions and run with WASI off. We cannot stub WASI from
   .NET: Extism host functions see Extism's memory, not the plugin's own linear memory that WASI
   calls write into.
2. **Reused instances keep plugin state.** A global counter in a plugin reads 1, 2, 3 across calls
   on a reused instance and 1, 1, 1 on fresh instances (`Known_gap_a_reused_instance_keeps_plugin_state_between_calls`),
   and the fuel a call needs changes with the instance's history. A partner plugin could therefore
   give different answers, or run out of fuel at a different point, depending on what ran before,
   which replay would not reproduce. Fresh instances fix it, at 0.13 ms p95 (Rust, Linux; 0.23 ms
   on Windows) and about 1.0 ms (JS, Linux; 2.0 ms on Windows) per call.
3. **Errors are text only.** The .NET SDK throws one `ExtismException` with a message for every
   failure, so the host maps codes by matching text. A plugin can fail with the message "plugin ran
   out of fuel" and be reported as fuel exhaustion (`Known_gap_a_plugin_can_imitate_a_runtime_error_through_its_message`).
   Harmless for a validator (it fails either way), but wrong in traces and support. The .NET SDK
   also has no call to read fuel used, which the design doc's execution traces want.
4. **The .NET runtime package lags.** `Extism.runtime.*` on NuGet is 1.13.0 (November 2025);
   the Extism runtime's GitHub releases are at 1.41.0 (October 2026), and its history shows a move
   to Wasmtime 48 LTS in September 2026. The .NET SDK had one release in the last year. Newer
   runtimes would need us to package the native library ourselves (BSD-3-Clause, so allowed).
5. **The JS build is not reproducible**: the same source gives a different `.wasm` hash on each
   build. The Rust build is reproducible. This matters for signed extension bundles.
6. **Money in plugins.** JSON numbers arrive as binary floats. Both validators convert to integer
   cents before comparing and summing, and that breaks on a correct line with a 6-decimal unit
   price: 1 × 1.005 is 1.01 in C# `decimal`, but `1.005 * 100` is 100.4999... as a double, so both
   plugins compute 1.00 and report `AMOUNT_MISMATCH` (`Known_gap_float_money_flags_a_correct_line_with_a_six_decimal_unit_price`).
   The review also found that JS `Math.round` and Rust `round` treat negative halves differently;
   both now round away from zero (scenario "negative price rounding half a cent"). Partner plugin
   kits should receive money as strings or minor units.
### Recommendation for Q6

Keep Extism. For the design doc:

- **Instances:** a fresh instance per command for partner plugins, so state cannot leak between
  commands and fuel counts stay reproducible. That fits the budget for Rust (0.13–0.23 ms p95). For
  plugins that are slow to start (JS), use a pool of instances that are never reused across
  tenants, and accept or test away the state risk; or look at Wasmtime's pooling allocator and
  copy-on-write snapshots, which Extism does not expose today.
- **Languages in year one:** Rust (and other languages whose PDK compiles without WASI, to be
  checked for Go and C#). TypeScript only after one of: (a) at packaging time
  (`extensions.install`), merge a deterministic WASI module into the plugin with `wasm-merge`
  (fixed clock from the command's business date, seeded random, no file system), or (b) Extism or
  the JS PDK offering a WASI-free build. Until then, a JS plugin would have the real clock.
- **Errors:** keep the typed wrapper; ask upstream for structured error kinds and fuel used in the
  .NET SDK, or call the C API directly for them.
- **Host functions:** every host function wraps its body in a catch-all (done here); this must be a
  rule for the kernel's host function layer.

## Q7. Policy conditions: CEL or JsonLogic

The design doc's examples, implemented in both languages and checked against JSON Schemas
generated from the C# command records with `System.Text.Json.Schema.JsonSchemaExporter` (built
into .NET, so no extra dependency and one contract):

1. Agent-submitted `purchase.post-invoice` over €5,000 or with a price variance over 2% needs the
   Purchasing lead.
2. RFQs under €1,000 run automatically; from €1,000 they need the Purchasing lead.
3. A vendor bank account change that comes from a document or an agent needs two Finance approvers
   (consequence classes).
4. Every command from a suggest-only agent needs its owner (conservative default).

12 scenarios, including the boundaries (exactly €5,000 and 2% run; €5,000.01 does not), give the
same decision in both languages (`PolicyTests`, 24 runs plus an agreement test). The engine returns
the most restrictive outcome: a deny overrides required approvals, and each required role keeps its
own approver count (Finance × 2 plus AgentOwner × 1). It fails safe: an unknown command type, an
envelope for a different command, or a condition that fails at run time is a deny.

### The same three rules in both languages

| Rule | CEL | JsonLogic |
| --- | --- | --- |
| Purchase invoice approval | `actor.kind == 'agent' && (payload.amount > 5000.0 \|\| payload.maxPriceVariancePct > 2.0)` | `{"and": [{"==": [{"var": "actor.kind"}, "agent"]}, {"or": [{">": [{"var": "payload.amount"}, 5000]}, {">": [{"var": "payload.maxPriceVariancePct"}, 2]}]}]}` |
| RFQ under €1,000 runs | `payload.estimatedAmount >= 1000.0` | `{">=": [{"var": "payload.estimatedAmount"}, 1000]}` |
| Bank account change | `provenance.source == 'document' \|\| actor.kind == 'agent'` | `{"or": [{"==": [{"var": "provenance.source"}, "document"]}, {"==": [{"var": "actor.kind"}, "agent"]}]}` |

CEL reads like the sentence in the design doc. JsonLogic is a syntax tree written out by hand;
nobody but a programmer will read or write it, and the UI would have to render it back into words.

### Comparison

| | CEL: Cel.NET 2.3.1 | JsonLogic: json-everything `JsonLogic` |
| --- | --- | --- |
| Licence | Apache-2.0 (all dependencies Apache-2.0, BSD-3-Clause or MIT) | MIT up to **5.5.0**. **6.x binaries ship under the Open Source Maintenance Fee EULA**: a fee for revenue-generating users above US$10,000 a year (source stays MIT; self-built binaries are exempt). We used 5.5.0 |
| Language | Google's CEL spec (used by Kubernetes, Envoy, Firebase); 4,000 stars | jsonlogic.com, a small informal spec |
| .NET implementation | Port of cel-java with checker, macros and conformance server. **One maintainer** (rayokota), 10 stars, 274 commits (52 in the last 12 months), 18 NuGet versions, last release September 2026, 118,000 downloads | Part of json-everything (1,281 stars, 60 contributors), 40 versions, 3.2 M downloads, actively maintained |
| Alternatives looked at | `Cel` (telus-oss, Apache-2.0, 877,000 downloads, proto-message types, no documented checker against declarations) | `JsonLogic.Net` (yavuztor, MIT, Newtonsoft, last release 2021) |
| Dependencies | Heavy: Antlr4, Google.Protobuf, Grpc.Core.Api, Apache.Avro, NodaTime, Newtonsoft.Json | Light: JsonPointer.Net, Json.More.Net |
| Type-checked against the schema before use | **Yes, by the library.** Each schema leaf is declared as a typed variable (`payload.amount : double`; a nullable field as a CEL wrapper type such as `google.protobuf.StringValue`, which checks like the scalar and may be null). The checker refuses unknown fields (`POLICY_UNKNOWN_FIELD`), mismatched types, also on nullable fields, and a non-boolean result (`POLICY_TYPE_ERROR`). Not checked: fields inside list elements (declared `list(dyn)`) | **No.** The library accepts a misspelt field, evaluates it as null and the policy never fires (`JsonLogic_alone_accepts_a_misspelt_field_and_the_policy_silently_never_fires`); it compares numbers with strings without complaint. Our own checker (about 110 lines) catches unknown fields, obvious type errors and a non-boolean result, but we own it and it does not look inside `some/all/map` |
| Enum values (`actor.kind == 'agnet'`) | Not checked | Not checked (neither does ours) |
| Decimal money | **No decimal type**: money is `double`. `payload.amount > 5000` is refused; authors must write `5000.0` | Numbers are compared as decimals; `5000` works |
| Evaluation, one decision (2 policies) | 8.1 µs p50, 11.5 µs p95 (Linux); 8.6 / 11.9 (Windows) | 2.7 µs p50, 3.3 µs p95 (Linux); 2.4 / 3.0 (Windows) |
| Load: generate 3 schemas, compile and check 6 conditions | 4–20 ms (p50 / p95), once at load | about 0.12 ms |
| Bugs found | **Double literals are parsed in the current culture**: `5000.0` is a parse error on a machine set to Estonian (decimal comma). Our wrapper parses under the invariant culture (`Known_gap_cel_net_parses_double_literals_in_the_current_culture`) | None found |

Both evaluate in microseconds, far below anything that matters next to the 100 ms simulate budget.
An evaluation error (for example calling a string function on a null field) **fails safe**: the
engine denies the command with `POLICY_EVALUATION_FAILED` (`An_evaluation_failure_fails_safe_by_denying_the_command`).

### Recommendation for Q7

**CEL, through Cel.NET, behind our own `IConditionLanguage` interface.** The plan's rule was "the
more mature, type-checkable option; readability breaks a tie". JsonLogic's .NET library is more
mature, but it is not type-checkable, and an approval policy that fails open on a typo is exactly
the failure the policy layer exists to prevent. CEL is checkable out of the box and easier for
Villem to read. To manage the risk of a one-maintainer port:

- pin the version, keep it behind the interface (as here), and run the cel-spec conformance suite
  and our policy scenarios in CI;
- parse under the invariant culture (done) and report the culture bug upstream;
- map money to `double` only for comparisons, and have the policy editor write literals with a
  decimal point (or normalize `5000` to `5000.0` before compiling);
- add a small check that string literals compared with enum fields are valid enum values;
- if Cel.NET stalls, it is Apache-2.0 and can be forked; the policies themselves stay portable CEL.

If JsonLogic were ever chosen, staying on 5.5.0 is the only option inside the allowed licences
without Villem's approval; 6.x would need a decision on the maintenance fee.

## Not covered

- Go and C# partner plugins (do their PDKs need WASI?).
- A deterministic WASI shim for JS plugins (proposed above, not built).
- Wasmtime pooling allocator or snapshots to make fresh JS instances cheap.
- Why fresh instantiation does not scale across threads.
- Running the plugin inside the real two-phase command path (Q8 measures simulate end to end).
- The Azure run; the numbers here are from a laptop.
- Policies over collections (for example "any line with variance over 2%"): CEL declares arrays as
  `list(dyn)` here, so fields inside list elements are not type-checked; a schema-backed CEL type
  provider would fix that.
- The cel-spec conformance suite against Cel.NET.

## Design doc changes proposed (not yet applied)

- *Extension model, Runtime, Sandbox*: "Memory and time limits are confirmed in a spike" becomes:
  fuel per call, memory pages and a wall-clock timeout per call are enforced from .NET (Q6). Add:
  one fresh instance per command for partner plugins; plugins that need WASI (today: TypeScript
  through extism-js) are not accepted until a deterministic WASI layer exists.
- *Extension model, Partner languages*: Rust first; TypeScript after the WASI layer.
- *Authorization and policies*: "a standard expression language (CEL or JsonLogic)" becomes CEL,
  type-checked against the generated command schemas when a policy is saved.
