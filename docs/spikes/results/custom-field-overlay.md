# Spike results: custom-field tenant overlay (#21)

**Question.** Can a tenant's custom fields be merged into the JSON Schemas generated from the C#
command records, and the `custom` object validated on every command, without hurting latency?

**Answer: yes.**

- **Per command, cached:** merge and validation add **about 5 µs** for a sales invoice with
  3 lines and 14 custom values. That is about 0.003% of the 150 ms p95 commit budget.
- **Cache miss:** **0.78 ms** to read the definitions from PostgreSQL and compile them. It
  happens once per tenant, process and schema change.
- **Memory:** 1,000 tenants × 20 fields take **27 MiB** in total, provided tenants share a few
  text patterns (see Memory).
- **Concurrency:** during a storm of concurrent `schema.add-field` commands, every stored row was
  validated against the schema its insert statement saw. With the commit-time check turned off,
  769 of 1,329 rows were not, so the test can tell the two apart.

Code: [`spikes/overlay/`](../../../spikes/overlay/) (throwaway). Design doc section: *Custom fields
without code* ("the contract becomes static schema plus tenant overlay").

## What was built

| Part | How |
| --- | --- |
| Static schemas | Built with the .NET 10 `System.Text.Json` `JsonSchemaExporter`; **no third-party library**. They are exported from the same `JsonSerializerOptions` that deserialize commands, so the schema and the deserializer agree by construction. Those options respect nullable annotations and required constructor parameters, refuse unknown and duplicate members, use strict numbers and kebab-case enums. Commands covered: `customer.create`, `item.create`, `sales.post-invoice` (with lines), and the four `schema.*` commands. |
| Custom-field slot | Marked on the record with `[property: CustomFields("sales-invoice-line")] JsonObject? Custom`. In the static schema the slot is a closed, empty object tagged `x-custom-fields`. |
| Field definitions | Four commands: `schema.add-field`, `change-field`, `remove-field`, `restore-field`. A pure `SchemaDecider` decides them: current definitions in, the new version or typed errors out. Types: text, number, money, date, yes/no, option list, link. Rules: required, max length, pattern, min/max, scale. Each field also has a default, Estonian and English labels, a placement and a filterable flag. |
| Storage | One PostgreSQL database per tenant, as in the design. `custom_field` holds one row per field version and is append-only (a trigger refuses UPDATE and DELETE). A one-row `schema_version` holds the counter and a `change_id`; both change in the same transaction as the field row. Values live in a `custom jsonb` column. |
| Overlay | A `TenantOverlay` is one tenant's latest field versions at one schema change, compiled: one validator per field, grouped by entity. Merged command schemas are built on first use and cached **as UTF-8 bytes**. |
| Validation | `CompiledField` turns one definition into two things: its JSON Schema, and a check that accepts exactly what that schema accepts. `CommandValidator` finds every slot in a command (header and lines) from the same attribute and serializer metadata. It validates each, applies defaults, and returns typed errors with the JSON path (e.g. `lines[1].custom.color`), the rule and a suggested next command. |
| Cache | One per process, keyed by tenant; each entry carries its schema version. The cache also records the oldest version it may still serve, so a slow load cannot put an older overlay back after an invalidation. A `schema.*` command invalidates the local cache after it commits. |
| Commit-time check | The insert carries `where (select change_id from schema_version) = @validated_change`, which costs **no extra round trip**. On a mismatch, the overlay is reloaded inside the same transaction and the command is validated again. After 2 optimistic attempts, the command takes a share lock on the version row. Before refusing a command, it checks that its overlay is still current, so a stale cache in another process cannot refuse a field that was just added. |
| Contracts | **MCP tools:** the merged schema reduced to a provider-safe keyword list (no `x-*`, no `multipleOf`). Labels survive as `title` and `description`. Tool names use only `[a-z0-9_]`, because Anthropic and OpenAI refuse dots. **OpenAPI 3.1 fragment:** the merged schemas unchanged; 3.1 is JSON Schema 2020-12, and the `x-*` keywords carry the UI metadata. `info.version` is the tenant schema version, and the `CommandError` schema is generated from its record. Snapshots are in `tests/Overlay.Tests/Snapshots/`. |
| Indexes | **Per filterable field:** a B-tree expression index on exactly the expression the filter builder emits: `(custom->>'region')`, `((custom->>'credit_limit')::numeric)` or `((custom->>'contract_end') collate "C")`. **Per table:** one GIN `jsonb_path_ops` index on `custom` for containment filters. Both are built `CONCURRENTLY` after the schema change commits. If a build fails, the change still succeeds and the result reports the index as pending. A build that fails part-way leaves an INVALID index, which the next run drops and rebuilds. |

## Numbers

Measured on Villem's laptop: .NET 10.0.9, 16 cores, PostgreSQL 17 in Docker Desktop (WSL2).
- In-memory figures: 20,000 iterations after warm-up.
- Database figures: 1,000–3,000 commands, sent one at a time.
- Command: `dotnet run -c Release --project spikes/overlay/src/Overlay.Bench`.

### Per command

| Measure | p50 | p95 | p99 | Alloc |
| --- | --- | --- | --- | --- |
| **Cached: lookup + validate a sales invoice** (3 lines, 14 values, defaults applied) | **4.7 µs** | **5.3 µs** | 8.2 µs | 2.5 KB |
| Validate `customer.create` (4 values + 2 defaults) | 1.6 µs | 2.1 µs | 2.5 µs | 1.0 KB |
| Cache lookup tenant → overlay; cached merged schema bytes | < 0.1 µs | 0.1 µs | 0.1 µs | 0 |
| Cold, in memory: deserialize + compile 20 definitions | 135 µs | 250 µs | 272 µs | 46 KB |
| Cold: merge one command schema (build + serialize)¹ | 59 µs | 72 µs | 106 µs | 50 KB |
| **Cold, database: load the overlay (20 fields) + compile** | **0.78 ms** | **1.04 ms** | 1.48 ms | |
| `customer.create` end to end: cached overlay, versioned insert | 0.98 ms | 1.19 ms | 1.42 ms | |
| Baseline: the same insert with no validation and no version check | 0.79 ms | 0.95 ms | 1.11 ms | |
| `customer.create` with the cache cleared before every command | 1.50 ms | 1.77 ms | 2.16 ms | |
| Comparison: NJsonSchema validating the whole invoice JSON | 122 µs | 155 µs | 312 µs | 78 KB |
| Comparison: NJsonSchema parsing one tenant's merged schema | 1.2 ms | 1.3 ms | 1.8 ms | 320 KB |

¹ Each percentile is a difference of two percentiles: building the overlay with the merge, minus
building it alone. That is not a true percentile of the merge itself.

End to end, the gap to the baseline was 0.09 ms (p50) in the first run and 0.19 ms in the run
above. It includes building the command and serializing the `custom` object with its defaults.
The database round trip dominates both paths, and the gap varies by about that much between runs.

### Memory, 1,000 tenants × 20 custom fields

| What is kept per tenant | Per tenant | 1,000 tenants |
| --- | --- | --- |
| Field definitions only | 12.7 KiB | 12 MiB |
| + compiled validators | 19.5 KiB | 19 MiB |
| + merged schemas of 3 commands (UTF-8) | **27.7 KiB** | **27 MiB** |

The first version measured 248 KiB per tenant. Two changes brought it down to 27.7 KiB:

- **Shared regexes.** A `NonBacktracking` regex costs **89 KiB**; an interpreted one costs
  1.4 KiB. Compiled patterns are now shared across tenants and versions, keyed by pattern text
  (a regex depends only on its text). The shared cache holds at most 4,096 distinct patterns.
- **Schemas as bytes.** Merged schemas held as `JsonNode` trees cost about 150 KiB per tenant;
  as compact UTF-8 the invoice schema is 4.5 KiB. A caller that needs a tree gets a fresh copy
  (46 µs to parse), so nobody can change the cached contract.

**The 27 MiB assumes tenants share their patterns.** In the measurement all 1,000 tenants use the
same one. Each distinct pattern costs 89 KiB, so the worst case is set by the new cap of 10
distinct patterns per tenant (`schema.too-many-patterns`, checked on add, change and restore):
about 0.9 MiB per tenant. Real tenants
will mostly reuse a few patterns (postcodes, codes), but that is an assumption, not a measurement.

### Correctness under concurrent `schema.add-field`

A trigger records `version_at_insert`, the schema version the insert statement saw. It runs
outside the command path, so it is an independent witness.

**The property:** every row was validated against exactly the version its insert saw. Its stored
value is then valid for that version, with defaults filled in.

| Run | Result |
| --- | --- |
| Benchmark storm. 4 writers add 100 fields (half of them required with a default). Meanwhile 16 writers on two "processes" send 2,400 commands; one process's cache is invalidated by its own add-fields, the other's never is. Took 0.58 s. | 1,368 committed; 1,032 refused (the field did not exist yet); 1,165 revalidations, **655 of them caught by the check at insert**. **0 rows validated against a different version than the insert saw; 0 rows invalid for the schema at insert.** |
| **The same storm with the check disabled** (mutation run) | 1,329 committed. **769 rows were validated against a different version; 392 are invalid for the schema at insert**: they lack a required field or its default. |
| Test `Concurrent_add_field_never_lets_a_command_commit_against_the_wrong_schema` (40 fields, 480 commands) | The same property holds. The check at insert fired at least once, and both caches reached the final version. |
| Test `Without_the_version_check_a_stale_overlay_commits_and_the_audit_catches_it` | The witness is not circular: with the check off, a stale overlay commits and the row shows version 0 validated, version 2 at insert. |
| Tests `A_restored_database_that_reuses_a_version_number_is_still_caught` and `A_restore_to_a_lower_version_is_adopted_after_one_mismatch` | After a simulated point-in-time restore, version 1 means a different set of fields; the `change_id` check catches it. A cache that saw version 5 adopts the restored version 2 after one failed insert, and the next command runs clean. |
| Oracle property test: 3,000 random commands, one in ten with a missing or null `custom`. The compiled validator is compared with NJsonSchema on the merged schema. | 1,489 accepted, 1,511 refused, **0 disagreements** |

### Why the unlocked check is enough, and what it assumes

A command validated at change *c* commits only if *c* is still current when its insert statement
runs. Suppose an add-field commits between that statement's snapshot and the command's commit.
The command is then equivalent to one that ran just before the add-field. Four conditions make
this a valid history and the reasoning hold:

1. **Schema commands never read entity rows.** Add-field reads only field definitions. A future
   rule such as "make a field required only when every row has a value", or a backfill check,
   would read entity rows and become write skew with the unlocked check. Such commands must take
   the version lock in exclusive mode and wait for in-flight commands, or the data commands must
   lock.
2. **A field's meaning never changes in place.** The type cannot change, options cannot be
   removed, and a removed field's name stays reserved.
3. **The serial order is not the commit order.** A row validated at *v* can commit after the
   change to *v+1*. Anything ordered by commit (event log, subscribers) will see it after *v+1*.
   Consumers must interpret a row by its recorded `schema_version`, never by its position in the
   log.
4. **Version numbers are not identities.** After a restore or point-in-time recovery the counter
   goes back, and the same number can mean other fields. So the check compares a `change_id` that
   is new for every change. When a command finds its overlay stale, the overlay it reads from
   the database replaces the stale one in the cache (`OverlayCache.Adopt`), whatever the version
   order, so the cache follows a restore after one failed insert. A newer change committing right after that read is caught by the next
   command's check the same way.

The share lock is only a fallback against starvation in an add-field storm. Normal commands take
no lock.

## Tests (144, all passing)

| Area | What they prove |
| --- | --- |
| Static schemas | Required and nullable members follow the constructor parameters. Objects are closed. Money is a number, dates are `format: date`, enums are kebab-case. The deserializer refuses what the schema refuses, duplicate keys included. Snapshots. |
| Merge | Every slot is filled, in the header and in the lines. The static schema is left untouched. Fields appear in placement order. A field is required in the input only when it has no default. When an entity has a required field, the `custom` slot itself becomes required and non-null. Two tenants get different schemas from one static contract. Merged-schema snapshots; cached bytes; caller-owned copies. |
| Validation per type | 16 accepted and 26 refused cases across all 7 types. They cover: exact decimals on the JSON token (`1e-30`, 29-digit values, `1.5e1`), bounds, leap days, ISO-only dates, option keys, max length in code points, wrong JSON types, trailing newlines against `$`, and unknown fields. Each error carries the path, the rule and the next command. Defaults never overwrite given values and never change the input. |
| Safe patterns | Translated patterns match the way JavaScript with the `u` flag does: `$`, `.`, `\r` and `\n`, and emoji counted as one character by `.` and `[^…]`. Add-field refuses `\d`, `\w`, lookarounds, named groups, backreferences and non-BMP characters. It also refuses what JavaScript cannot compile though .NET can: `\-` outside a class, a bare `]` or `}`, a `{` that is not a quantifier, a quantifier with nothing to repeat, and `[` inside a class. Field names and option keys with a trailing newline are refused. Each tenant has a budget of distinct patterns, also checked on restore. |
| Oracle | The merged schema and the compiled validator accept exactly the same commands, including a missing or null `custom`. |
| Versioning and hide | Every change is a new version. The type cannot change. Options can be added but not removed. Removing a field hides it from the schema and refuses new values, but keeps stored data. Names stay reserved until `schema.restore-field`. Tightened rules apply to new commands only. History is append-only in the database. |
| Cache and commit check | Loads once. Invalidation works. A slow load cannot bring back a stale overlay, and an older overlay never replaces a newer one. Concurrent offers and invalidations are safe, and tenants are independent. A second process with a stale cache revalidates at commit and is never wrongly refused. The concurrent property test, the mutation test and the restore test are described above. |
| Indexes | Filterable fields get an index; other fields do not. Equality, range and date filters use their expression index, and containment uses GIN. As a control, an unindexed field is scanned. Making a field filterable later builds its index. |
| Contracts | MCP and OpenAPI snapshots. Every keyword in every tool schema is checked against an independently written list of provider keywords, as are `type` values and closed objects. Tool names are `[a-z0-9_]`. Tool schemas carry no `multipleOf`, while the full contract keeps it plus `x-scale`. |

The tests were written by the implementing agent, not by a separate test-author agent. Spikes
need no spec under `docs/process.md`. The independent `code-reviewer` found the circular
concurrency check, which is now fixed.

## Findings and risks

1. **JsonSchema.Net is no longer free for us.** json-everything's NuGet binaries (JsonSchema.Net
   8 and later, now 9.6) ship under an "Open Source Maintenance Fee" EULA. Users with revenue of
   US$10,000 or more pay a monthly fee for the binaries; the source stays MIT. That counts as
   "costs money", so I did not use it. The built-in .NET 10 exporter is enough for generation.
2. **General JSON Schema validators do not belong on the hot path.**
   - NJsonSchema is about 25× slower (122 µs vs 4.7 µs) and allocates 78 KB per command.
     Parsing a schema costs 1.2 ms and 320 KB per tenant.
   - It also rounds numbers past 28 digits, as `decimal` does. So it cannot be the arbiter of
     precision; the token-level unit tests are.
   - It is a good *oracle* in CI.
   - Corvus.JsonSchema (Apache-2.0) generates C# with Roslyn, which rules it out per tenant at
     runtime.
3. **`multipleOf` and JavaScript.** In binary floating point, 0.07 / 0.01 is not an integer, so
   Ajv refuses valid amounts against `multipleOf: 0.01` unless `multipleOfPrecision` is set.
   - **Kernel:** enforces precision itself, on the JSON token.
   - **Full contract:** keeps `multipleOf` (exact for decimal-based validators) and adds `x-scale`.
   - **MCP tool schemas:** drop `multipleOf`.
   - **Browser and partner code:** must use `x-scale`.
4. **Regex dialects differ on everyday syntax.** In .NET, `$` also matches before a final
   newline, `\d` and `\w` are Unicode classes, and `.` matches `\r`. ECMA-262 (JSON Schema,
   browser, partner plugins) differs on each. .NET also counts UTF-16 units where JavaScript
   with `u` counts code points, and it compiles patterns that JavaScript refuses (`\-` outside a
   class, a bare `]`, class subtraction). One such pattern would make Ajv refuse the whole
   command schema. Tenant patterns are therefore limited to a subset that compiles and reads the
   same in both, and the kernel runs a translation of it (`Fields/SafePattern.cs`). The subset
   was checked case by case against Node, not proven complete; #36 should keep a test that
   compiles every accepted pattern in a real JavaScript engine.
   - The same `$` flaw let the field-name rules accept `"region\n"`. The rules now end with
     `\z`, and DDL quotes identifiers and literals regardless.
   - Linear-time matching (`NonBacktracking`) is needed because patterns run on shared CPU. A
     match timeout is a refusal, not a crash.
   - **A promoted version must drop the match timeout (#568, 22 Dec 2026).** A timeout reads
     the wall clock, so whether a value matches would depend on how loaded the machine is, which
     design rule 2 forbids in validation. The spike's 50 ms timeout did exactly that in CI: the
     first match of a fresh regex builds its states lazily and can pass 50 ms, and then .NET
     either throws or, when the deadline passes on the input's last character (.NET 10.0.2),
     returns "no match". `NonBacktracking` already runs in time linear in the input, so cap the
     input length instead (a bound checked before matching, e.g. the field's max length).
5. **Required constructor parameters.** With `RespectRequiredConstructorParameters`, a nullable
   parameter without a default (`string? VatNo`) is *required* and must be sent as `null`.
   - Optional command fields therefore need `= null` defaults in the records.
   - `WhenWritingNull` serialization breaks round trips of such records, so it is off.
   - A duplicate key inside a `JsonObject` slot throws `ArgumentException`, not `JsonException`.
     `AllowDuplicateProperties = false` does not cover it, so the command reader translates it.
6. **Static decimals carry no precision.** `quantity` and `unitPrice` export as a plain
   `number`. #33 needs precision attributes for money, quantity and unit cost.
7. **Money custom fields use 2 decimals.** Real currency precision depends on the document's
   currency (JPY has 0). Open question: store a money field as an amount in the document's
   currency, or as `{amount, currency}`.
8. **Link fields are checked for shape only.** Whether the linked record exists is a read. It
   belongs in the handler and in the Q2 read set, not in the pure validator.
9. **Indexes.**
   - `CREATE INDEX CONCURRENTLY` cannot run in a transaction, so a field is usable before its
     index exists, and building it on a big table takes time. A failed build leaves the index
     pending, so production needs a reconcile pass, which the spike does not have.
   - After a bulk load, the GIN pending list made the planner ignore the GIN index until
     `VACUUM`. Autovacuum normally handles this; data migration must run `VACUUM ANALYZE`.
   - Text-to-date casts are not immutable, so date filters compare ISO text under
     `collate "C"`. `format: date` is only an annotation in 2020-12, so date schemas also
     carry a pattern.
10. **Contract surfaces need push invalidation.**
    - **Commands are covered:** a process with a stale cache notices at its next command for
      that tenant (one failed insert plus a reload, about 1 ms, once; after a restore too,
      because a database read is adopted even at a lower version).
    - **Contract surfaces are not:** a process that only serves `tools/list` or OpenAPI never
      runs a command. It would keep advertising removed fields and miss new required ones.
      Clients would never get MCP `tools/list_changed`.
    - **Fix:** a `LISTEN tenant_schema` listener, or a version check per contract request, is a
      requirement for those surfaces. `pg_notify` is already sent on commit. The listener must
      reload and `Adopt`, not just `Invalidate`: invalidation only moves forward, so it would
      miss a restore.
11. **Required fields added later** apply to new commands only, so existing rows lack them.
    Update commands must not demand them retroactively; the spike has create commands only.
12. **`schema.change-field` uses null for "keep",** so a default cannot be cleared. The real
    command needs an explicit clear.

## Not covered

- **Read side:** views, grids and reports showing hidden fields (flagged `x-hidden`) for history.
- **Policies:** CEL or JsonLogic (Q7) type-checked against the merged schema.
- **UI:** form rendering from `x-placement` and `x-labels`.
- **Partner Extism plugins:** their types are generated from the static schema at build time, so
  they must treat `custom` as a dynamic map. They can read the tenant's field list through a host
  call.
- **Cache plumbing:** the `LISTEN/NOTIFY` listener (a requirement, see finding 10); the index
  reconcile pass; single-flight loading (concurrent misses each load, which is harmless at
  0.78 ms).
- **Scope:** only `customer.create` goes through the store; no Azure run.

## Recommendation for #33 (contract generation) and #36 (custom fields)

**#33. Contract generation:**

- Generate schemas with the built-in `JsonSchemaExporter` from the kernel's single
  `JsonSerializerOptions`, so the deserializer and the schema agree by construction.
- Name and describe commands with an attribute. Mark custom-field slots with
  `[CustomFields(entity)]`.
- Add precision attributes for decimals that emit `x-scale` (and `multipleOf` in the full
  contract). Give optional record parameters defaults. Read commands through one function that
  turns every malformed input into a `JsonException`.
- Snapshot-test every generated schema.
- MCP tools: pass schemas through a provider-safe keyword filter (no `multipleOf`) and use
  `[a-z0-9_]` names.
- OpenAPI 3.1: keep the `x-*` metadata, and use the tenant schema version as `info.version`.

**#36. Custom fields:**

- **Definitions:** append-only versions, decided by pure handlers, with a per-tenant schema
  version and a per-change id. Schema commands read definitions only, never entity rows (make
  this an explicit rule).
- **Validation:** a compiled validator built from the same definition as the field's schema, not
  a general JSON Schema validator. Count decimals on the JSON token. Allow tenant patterns only
  in the safe subset, with shared compiled regexes and a per-tenant budget. Keep an independent
  validator as a CI oracle.
- **Caching:** one compiled overlay per (tenant, schema change) per process. Cache merged schemas
  as UTF-8. Push invalidation with `LISTEN/NOTIFY` for the contract surfaces.
- **Commit:** put the schema change id in the command's read set (the `where change_id = @c`
  predicate here; Q2's commit-time check in the kernel), with a share-lock fallback. Consumers
  interpret rows by their recorded schema version.
- **Indexes:** one expression index per filterable field, built concurrently after commit from
  the same expression the filter builder uses, plus a GIN index for containment and a reconcile
  pass for pending builds.

**Design doc.** No decision changes. Worth adding to *Custom fields without code*:

- the schema change id in the command's read set;
- names are reserved after removal, and type changes and option removal are refused;
- the safe pattern subset;
- precision as `x-scale`;
- the provider-safe tool schema rule.

## Dependencies

| Package | Licence | Where | Why |
| --- | --- | --- | --- |
| Npgsql 10.0.3 | PostgreSQL | overlay library | already used by the kernel spike |
| Testcontainers.PostgreSql 4.16.0 | MIT | tests, benchmark | throwaway PostgreSQL 17 |
| NJsonSchema 11.6.1 (+ Namotion.Reflection 3.5.0, Newtonsoft.Json 13.0.3, both MIT) | MIT | tests and benchmark only | independent validator: the oracle, and the comparison figure |
| xunit 2.9.3, Microsoft.NET.Test.Sdk, coverlet | Apache-2.0 / MIT | tests | as in the kernel spike |

Rejected:
- **JsonSchema.Net:** maintenance-fee EULA on the binaries.
- **Corvus.JsonSchema:** generates code with Roslyn at runtime for each schema.
