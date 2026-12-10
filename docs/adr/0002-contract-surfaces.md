# ADR 0002: Generated contracts, REST and MCP surfaces

Status: accepted (issues #31, #107). Date: 2026-11-05.

Decisions made in code that the design doc does not spell out. They follow the recommendations of
the custom-field overlay spike (`docs/spikes/results/custom-field-overlay.md`).

1. **One generator, built in.** Schemas are exported with the .NET 10 `JsonSchemaExporter` from
   `ContractJson.Options`, which commands are also read with, so schema and reader agree by
   construction. No third-party schema library (JsonSchema.Net now carries a maintenance-fee EULA).
   OpenAPI is assembled from the same schemas by `NewDay.Contracts`, not by
   `Microsoft.AspNetCore.OpenApi`: the commands share one dynamic route, and an endpoint-based
   generator could not show one schema per command.
2. **Strict at the boundary.** `ContractJson.Options` is the kernel's `KernelJson.Options` plus strict
   numbers (`"100"` is refused for a number), exact (case-sensitive) member names, no duplicate members
   and enum names only. The kernel's own options are unchanged. `[Scale]` is enforced by the reader on
   the JSON token text, so `1e-30` is not silently read as 0. The exporter's `$ref` pointers (written
   when a type appears twice) are inlined, so every schema stands alone. REST accepts only bodies sent
   as `application/json` (415 otherwise), so a cross-site form post cannot run a command.
3. **Metadata on the record.** Labels and hints are language-tagged attributes in
   `NewDay.Kernel.Abstractions` (`[Label("en", …)]`, `[Label("et", …)]`, `[Hint(…)]`), so the core names
   languages, not countries, and more languages need no code change. An English label is derived from
   the member name when none is given. `[Scale(n)]` gives decimals `x-scale` and, in the full contract,
   `multipleOf`.
4. **Three outputs from one schema.** The full schema (with `x-labels`, `x-hints`, `x-scale`,
   `x-contract`, `x-module`) goes into OpenAPI 3.1 and the UI metadata (`GET /contracts`). MCP tool
   input schemas are the same schema reduced to keywords every LLM provider accepts (no `multipleOf`,
   no `x-*`); tool names are the contract name with `.` and `-` turned into `_`, at most 64 characters.
   Generation fails at startup if two contracts map to one tool name.
5. **Checked-in contracts.** The shipped distribution's contracts are generated into `contracts/`
   (`openapi.json`, `mcp-tools.json`, `ui-metadata.json`) and a test fails when they differ from what
   the code generates (scenario M1). They live outside `tests/` on purpose: adding a command changes
   them, and that should be visible in review without needing the approved-tests label. Regenerate with
   `NEWDAY_UPDATE_CONTRACTS=1 dotnet test --filter Contract`. The shipped module list moved to
   `NewDay.Server.Distribution` so the server and the drift test use the same list.
6. **One gateway for both surfaces.** REST and MCP run the same checks in the same order: caller
   (401), command name (404), access policy (403), payload (400), kernel (503); then simulate or
   execute. A command's MCP tool executes it; `simulate` takes a plan and never commits.
7. **Seams for other workstreams.** `ICallerContext` (identity: who calls, tenant, company, scopes,
   on-behalf-of), `ICommandAccessPolicy` (identity: which commands a caller may use; also filters
   `tools/list`), `IExplainService` (audit, #33) and `ITenantContractOverlay` (custom fields, #36).
   Development stand-ins are registered with `TryAdd`, so a real implementation replaces them. The
   development caller and the allow-all policy answer only in the Development and Testing
   environments; elsewhere every call is unauthenticated, and a real caller without a real policy is
   refused (`auth.no-access-policy`), so a half-installed identity fails closed. **Deployed shared
   environments must therefore not be named Development or Testing** (e.g. the dev Azure deployment
   should run as `Staging`). The tenant overlay is applied to listing, reading and running commands
   alike (`ContractSet.WithCommandSchemas` builds a tenant's set); OpenAPI stays static and public.
8. **Stateless MCP over Streamable HTTP** (official C# SDK, Apache-2.0). Each request resolves its
   caller from its own HTTP context, which fits per-request tokens and tenants; no session state.
9. **The command id stays in the payload.** Callers (UI, agents) generate the idempotency key per
   intent and reuse it on retry, so simulating and then executing the same input commits once.
10. **Required in the contract, nullable in C#** (30 Nov 2026, #216, spec vat-from-item decision 5).
   `[RequiredInContract]` on a member puts it in the schema's `required` list (and drops the exporter's
   `default`) although the C# parameter keeps a default. Used where callers must state a value but
   stored or typed values may still lack it, e.g. `vatTreatment` on `customer.create` and `vendor.create`:
   the reader still accepts the member left out, and the handler refuses it with its own typed error
   (`customer.vat-treatment-required`), so REST, MCP and typed callers get the same refusal. The schema
   is stricter than the reader only for such members.

Open:
- `CommandContext` has no place for "acting on behalf of", so the kernel receives the agent as the
  actor but not the person it acts for (`Caller.OnBehalfOf`). Recording both for the audit (M3) needs a
  field on `Actor` or `CommandContext`, to be settled with identity (#46, #47) and audit (#33).
- MCP tool arguments arrive as a dictionary from the SDK, so a duplicated argument key cannot be
  detected there (REST refuses it).
- An unknown MCP tool answers a tool error (`contract.unknown-command`) rather than JSON-RPC -32602;
  agents read the typed error either way.
- An unauthenticated MCP request fails inside MCP; HTTP 401 with `WWW-Authenticate` (needed for OAuth
  discovery) comes when identity adds `RequireAuthorization()` to the endpoint group.
- `destructiveHint` is false for every command tool (posting is corrected by reversal); revisit when
  commands that remove master data exist.
- Contract surfaces need push invalidation once tenants have custom fields (spike finding 10).
- Commands are still read into the static record, which refuses unknown members, so an overlay must
  add tenant fields only inside a custom-fields slot of the record (the spike's `[CustomFields]`
  member, to come with #36), never as new top-level members.
