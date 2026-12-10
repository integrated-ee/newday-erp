# ADR 0035: Demo data generator: a tool outside the product, one engine with three targets, deterministic ids and clock, lanes, a two-sided production guard

Status: proposed with `docs/specs/demo-data.md` (#406); accepted when the spec is approved. Villem approved the
two-sided guard (7) and the dev agent client (6) on 4 Dec 2026. Revised after the `code-reviewer` review of PR #491.
Date: 2026-12-04. Decisions are logged on #194 for Villem's later review; they revise item 116 where they differ.

**Context.** The design doc requires that every state change is a command (rule 1), that the core is deterministic
(rule 2) and that everything can be simulated (rule 3). It says the system runs locally with one command and that
external services have local fakes. It does not say how demo environments are filled, where such a generator lives,
how it acts, or how it is kept away from production. Villem asked for a reusable tool that builds a realistic
project company with two years of history (#406).

**Decisions.**

1. **A tool, not a product feature.** `tools/NewDay.DemoData` is a console application and library. Nothing in `src/`
   references it (architecture test). There is no host command that generates data, so the shipped server cannot be
   asked to fill a production tenant.
2. **One engine, three targets.** The engine decides command plans from its options, seeded random streams, its own
   model of the company and the results of its earlier plans. It never reads the target to decide. Targets:
   - `local`: an embedded host (`ServerApp.Build` as `Development`, without the web server or hosted services) on
     the server's database, key store and erasure log. It refuses while a server runs on the database (detected by
     the subscriber leases). Commands are round-tripped through the strict contract JSON;
   - `api`: `POST /plans` with tokens through the real gateway;
   - `memory`: the test kit's in-memory kernel, given the dev tenant's identity.

   In process, every step is checked against the seeded permission sets, and reads go through a `TestServer` over the
   embedded host. So all targets fail and read alike. Equality of plans and ledger between `local` and `api` is a
   test. MCP is not a target: it has no plans.
3. **Determinism.**
   - Ids are UUID version 5 over (seed, company name, scenario@version, Today, module@version, key). The company id is
     only over the company name, so one name is one company.
   - Random numbers come from SplitMix64 streams per module, with pinned bounded draws (rejection sampling), weighted
     choice and Fisher–Yates shuffle.
   - In `local` and `memory`, a `DemoClock` (`TimeProvider`, `AsyncLocal`, throws when unset) gives every plan of a
     parallel stage the same instant on its business day, with strictly later instants for later stages and days.
     So `committed_at` never decreases along commit order, and known-as-of reads stay right. `ServerApp.Build` takes
     the clock as a code-only parameter; `Program` always uses `TimeProvider.System`.
   - Three fingerprints: plan, ledger (sorted with the command id as a tie-breaker), and state. The state fingerprint
     opens sealed personal data, because subject keys are random.
4. **Lanes and barriers.** A business day runs in stages; the lanes of a stage run in parallel. Two lanes of one
   stage never share an event stream, a record or a number series. Synchronous projection rows they share must be
   commutative. Time is split by resource, because the resource-day row has one writer. The lane count is a constant
   of the scenario version. The engine checks the rule from each plan's result. A plan is one lane's work of one day,
   at most 250 steps (ADR 0032).
5. **Resume through the kernel's idempotency.** A rerun resends the same ids; committed plans are duplicates. The
   manifest (the options) is in the `demo` source of the `company.create` plan itself, so it commits atomically with
   the company. A company with other options, or without a manifest, is refused before anything is sent. Preflight
   checks token scopes before the first plan, and each actor's per-company commands right after the access step.
6. **Actors.** The generator creates no identities. Each command has one fixed actor:
   - the owner (Admin) for what the Accountant role and the agent lack (setup, VAT, periods, rates) and for the
     managing partner's approvals and four-eyes confirmations;
   - the accountant (Accountant) for the person-only work Bookkeeping covers (journals, VAT treatment, callbacks) and
     credit memos;
   - the bookkeeping agent for the routine work: the client `newday-demo-data`, which the dev identity seed
     registers in Development and Testing only, owned by `accountant@dev`, with a ceiling of exactly the agent's
     commands **[V]**.

   The accountant gets the Accountant role for every company (`companies: null`), so their access to Demo OÜ is
   kept. Plans the policy engine stores for approval are approved by the owner. In process the recent sign-in is
   fabricated from the demo clock; over REST the step-up commands run in setup, and a stale sign-in stops the run
   with a resumable error.
7. **Production guard on both sides [V].**
   - The client refuses: a database host that is not loopback (every host of a multi-host string); a caller
     environment of Production; a tenant other than the dev tenant; a running server (`local`); a URL whose first
     label has no whole test token (`api`); a Today later than the current date; and any tenant with a company outside
     the fake registry range, except the dev seed's Demo OÜ, exempt by id.
   - The server shares one rule, moved from Server's `DemoCompanySeed.Enabled` to Host's `DemoData.Allowed`, and
     reports it as `demoDataAllowed` in `GET /system/modules`. Host declares a provenance source kind `demo`, exempt
     from the existence check and allowed on tenant-level plans. When `demoDataAllowed` is false, the gateway refuses
     any request with a `demo` source with 403, before any other check, on REST, plans, simulate and MCP.
   - This stops misconfigured clients, not malicious ones.
8. **Stand-ins where the system has no outside world.**
   - The generator is the bank (`DemoBank`, bank code `99`); statements enter only through `bank-statement.import`.
   - VAT (`KMD`, and `VD` with EU sales) is filed with channel `manual`, so no demo filing can reach a tax authority.
   - Payroll and depreciation are journals until their modules exist.
   - The EU pack's `ecb-rates` schedule is paused in setup.
   - Identifiers are clearly fake: registry codes and VAT numbers with wrong check digits, Estonian IBANs at bank code
     `99` for every party, phones in the ITU-reserved `+999`.
9. **Versioned scenario modules.** Building blocks (company, parties, people, bank, payroll, month end, CRM) and domain
   modules (projects, contracts, trading, later manufacturing) are composed into versioned scenarios. A version is
   part of every id and of the manifest, and old versions stay buildable.

**Consequences.**
- Four small product changes, with their component pages, and the contracts regenerated:
  - `demoDataAllowed` in `SystemOverview` (Kernel), filled by Host, with the rule moved from Server to Host;
  - the `demo` source kind and the gateway's 403 (Host, Contracts);
  - the code-only `TimeProvider` parameter of `ServerApp.Build` (Server);
  - the dev agent client `newday-demo-data` (Host).
- The in-process targets skip only the HTTP edge. The permission-set check and the `api` target with DD15 cover that
  gap.
- On a laptop the server is stopped while the generator runs.
- A changed scenario needs a new company; demo companies are rebuilt, not migrated.
- No new dependency; fake-name lists live in the repository.
