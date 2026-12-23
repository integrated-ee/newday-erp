# MCP parity: reads, files and module routes over MCP (#578)

**Goal.** Villem, 5 Dec 2026: everything a person can do in the UI must be possible over the API and MCP, in the same
way. Commands already are: one contract generates REST, the MCP tool and the UI metadata, and every call goes through
`CommandGateway`. This spec does the same for the rest:
- **reads** (records, lists, lookups, the queue, companies, principals, history) become a small set of generic MCP read
  tools with a typed target, generated from the read contracts;
- **uploads** (bank statements, inbox files, attachments) become MCP tools that take the file as base64, capped at
  10 MiB of file over MCP (decision 5);
- **downloads and previews** (payment files, attachments, document previews, document status) become MCP tools that
  return the file as an embedded resource;
- **module routes** not yet declared (the two VAT period routes) are declared and become tools; `preview_report`
  becomes a tool; `execute_plan` gets its tool;
- every MCP tool runs the REST route's own handler: the same authorization, redaction ([agent-redaction](agent-redaction.md),
  #576), paging limits and refusals;
- an architecture test fails when a REST route has no MCP counterpart and is not on an explicit allow-list with a
  reason.

**Status.** Draft by the orchestrator's spec agent, 5 Dec 2026, for Villem's approval. Villem answered its security and
product questions on 5 Dec 2026, as recommended (*Villem's answers*). Built after #576: no read opens to
MCP before agent redaction holds.

**Issue.** #578. Builds on [generated-module-routes](generated-module-routes.md) (#376: `EndpointContract`,
`AgentReadable`, `MapContract`, `EndpointToolCalls`, the drift check GR15–GR19), [file-upload](file-upload.md) (#371:
multipart uploads, `MultipartUpload`, route operations), ADR 0008 (the read surface and the MCP `explain` tool) and
[agent-redaction](agent-redaction.md). Touches NewDay.Contracts (tool generation, tool calls, the parity list),
Kernel.Abstractions (`EndpointContract`), the Banking, Documents, Inbox and TaxReturns routes, the host and the
generated contract files.

**Design doc.** Main tab, *Agent and tool layer*: "Tools exposed over MCP and REST: command tools ..., simulate,
explain, query: typed queries over projections with filters, aggregation and paging, so agents never pull whole
tables." This spec builds that `query` tool and its siblings. It also follows *Untrusted input*: document content
stays with people (agent-redaction decision 9). No design-doc decision changes.

**MCP.** As of the current specification (2025-06-18, and 2025-11-25): a tool call's `arguments` is a JSON object
(`tools/call`); a tool result holds `content` blocks (`text`, `image`, `audio`, `resource_link` and embedded `resource`
with `text` or base64 `blob`) and optional `structuredContent`. **There is no client-to-server file primitive.**
Resources are exposed by the server and read by the client (`resources/read`); elicitation asks the user for primitive
form values, not files. A file sent by a client to a tool is therefore a value in `arguments`.

Notation as in `docs/specs/slice-1.md`: **Given** state · **When** a REST request or a tool call · **Then** a tool list,
a result, an HTTP answer or a typed error (`code`, field, rule). "Deep equal" compares JSON values.

## Decisions

These are the orchestrator's decisions under Villem's delegation (5 Nov), logged on #194 with this spec's PR. The
security choices (the MCP upload cap in decision 5, and agent-redaction decisions 1 and 9 that this spec relies on) were
approved by Villem on 5 Dec 2026 (*Villem's answers*).

1. **[orchestrator] Every REST route has an MCP counterpart, or a reason on the allow-list.** The parity test (MP100)
   enumerates the routes a built host serves and requires each to be one of:
   - a **command route** (`/commands/{name}`, `/commands/{name}/simulate`, `/simulate`, `/plans`): the command tools,
     `simulate` and `execute_plan` (decision 7);
   - a **fixed tool route**: `POST /explain`, whose tool is `explain` (ADR 0008 item 7). `describe_read` is a fixed
     tool too, with no route of its own (decision 3);
   - a **generic read route** of `ReadRoutes` (decision 3): its generic read tool;
   - a **declared endpoint** (`EndpointContract`) mapped with `MapContract` whose contract makes a tool
     (`AgentReadable`, or `AgentWritable`, decision 5);
   - an entry of **`McpParity.AllowList`** (decision 9): method, path template and a non-empty reason.

   The list is data in `NewDay.Contracts`, so the reference documentation lists it. Each entry says where it is mapped
   (`Always`, `IdentityHost`, `Development`); a stale entry (no route matches it in a host where it should be mapped)
   fails the test too. The test runs the shipped host in Testing and, for `IdentityHost` entries, the identity host the
   identity tests already start.

2. **[orchestrator] Reads are grouped behind generic tools with a typed target, not one tool per read.**
   - **Count.** Main has 97 queries, 62 record types and 59 lookups: 218 tools if each became one, on top of 271 tools
     today (260 command tools, `simulate`, `explain` and 9 declared read tools). Several clients cap the tools of one
     request (OpenAI's API and VS Code at 128); every tool definition also costs the model context on every turn.
   - **Precedent.** `explain` is one tool with a `kind` and that kind's fields (ADR 0008 item 7), because provider-safe
     schemas have no `oneOf`. The design doc names one `query` tool.
   - **Typed target.** Each generic tool names its target with an `enum` generated from the catalog (query names,
     record entities, lookup entities) in the caller's tenant view (the custom-field overlay, as `tools/list` builds the
     command tools). A wrong name is refused by the schema-checking client, or by the route's own `query.not-found` and
     record-not-found errors.
   - **What varies per target** (a query's filters, ranges, sortable columns, a record's fields) is not in the tool
     schema. `describe_read` returns it, generated from the same metadata `/contracts` serves (decision 4). An agent
     calls it once per target.
   - **Declared module endpoints keep one tool each** (they are few, with their own arguments, as since #376).

3. **[orchestrator] The generic read routes are declared once, and REST and MCP use the declaration.**
   - `NewDay.Contracts.ReadRoutes` lists `ReadRoute(string Method, string Path, string ToolName, string Title, string
     Description, Type Input, Type Response)` for each of the generic read routes: seven here, nine since 22 Dec 2026 (#122, docs/specs/global-search.md; #116, docs/specs/approval-review-card.md). `ReadEndpoints.Map` maps each from its declaration with
     `MapRead(route, handler)`, which sets the route name to `ToolName`. Today's paths stay; the route names become the
     tool names, so `run_query` becomes `query` and `lookup`, `get_record`, `list_companies`, `get_queue`,
     `get_principal` stay (`get_history` was already the history route's name):

     | Route | Tool | Input record (members, camelCase on the wire) |
     | --- | --- | --- |
     | `GET /companies` | `list_companies` | none |
     | `GET /queue` | `get_queue` | `QueueReadInput(int? Limit, string? After)` |
     | `GET /queries/{name}` | `query` | `QueryReadInput(string Name, IReadOnlyDictionary<string, IReadOnlyList<string>>? Params, string? Q, string? Sort, int? Limit, string? After)` |
     | `GET /records/{entity}/{id}` | `get_record` | `RecordReadInput(string Entity, string Id)` |
     | `GET /lookup/{entity}` | `lookup` | `LookupReadInput(string Entity, string? Q, int? Limit, IReadOnlyDictionary<string, IReadOnlyList<string>>? Params)` |
     | `GET /principals/{id}` | `get_principal` | `PrincipalReadInput(string Id)` |
     | `GET /history/{category}/{key}` | `get_history` | `HistoryReadInput(string Category, string Key)` |
     | `GET /search` (#122) | `search` | `SearchReadInput(string Q, string? Types, int? Limit)` |
     | `GET /approvals/{approvalId}` (#116) | `get_approval` | `ApprovalReadInput(string ApprovalId)` |

   - **Path and query from the record.** A member named like a path parameter goes into the path; every other member
     is a query parameter of the same name; `params` entries are added as query parameters as they are (a filter
     `status=open`, a range `bookingDateFrom=2026-11-01`, a repeated filter as several values). The route parses its
     query string as today, so REST and MCP accept and refuse the same things.
   - **Reserved names.** A `params` key equal to a member of the input record or a path parameter (`name`, `entity`,
     `q`, `sort`, `limit`, `after`) is refused `contract.invalid-payload` (field `params.{key}`, rule
     `reserved-parameter`) before the route runs, so a filter can never shadow paging or the target.
   - **The record and the route agree** (MP107): every member of an input record is a parameter its route accepts,
     and every fixed parameter the route parses (`limit`, `after`, `q`, `sort` for queries; `q`, `limit` for lookups) is
     a member. The record is the typed description of the route's fixed parameters; the per-query filters stay in the
     read metadata, which `describe_read` serves.
   - **`get_history`** takes no `includeFreeText`: the MCP caller is a redacted reader (agent-redaction decision 1), so
     the REST parameter would be ignored anyway.
   - **OpenAPI from the same declaration.** `OpenApiDocument.AddReadPaths` and the history path, hand-written today
     (`OpenApiDocument.cs`), are generated from `ReadRoutes.All`, so the read routes have one definition. Their
     `operationId`s are the tool names: in `contracts/openapi.json` (and the toy snapshot
     `tests/NewDay.Contracts.Tests/Snapshots/toy/openapi.json`) `run_query` becomes `query`; the others are unchanged.
     `GET /views` (`list_views`) is allow-listed, not a read route, and keeps its hand-written path.
   - **`describe_read` is a fixed tool, like `explain`.** Input `DescribeReadInput(string Kind, string Name)` (`kind`
     is `query`, `record` or `lookup`); `McpHandlers` answers the `queries[]`, `records[]` or `lookups[]` entry of the
     caller's `/contracts` document for that name, built by the same code: the untrusted fields flagged and left out of
     `search` and `sortable` (agent-redaction decision 7). It reads only the generated metadata and has no route;
     `GET /contracts` stays on the allow-list once (decision 9).
   - The `explain` tool stays as it is (ADR 0008 item 7).

4. **[orchestrator] One code path: a tool call runs the route's own handler.** `EndpointToolCalls` (GR12) is generalised
   to `RouteToolCalls`: a tool call becomes a request to the route (path and query from the input as decision 3, the
   body for POST routes, the multipart body for uploads, decision 5), with the MCP caller's resolution (`http.Items`, so
   the caller is the MCP caller and `SeesUntrustedText` is false), and the route's own handler answers.
   - **Authorization** is therefore the route's: `IReadAccessPolicy.CheckRead` for generic reads; for declared
     endpoints, the declared operation or command once, before the arguments (GR32).
   - **Paging** is the route's: `limit` 1–500, default 100 for queries and the queue; 1–100, default 20 for lookups;
     `after` cursors. Over MCP the cursor of the next page comes back in the result (below), not in a header.
   - **Redaction** is the route's (agent-redaction decision 4). Every MCP caller is a redacted reader.
   - **Results.** A 2xx JSON answer is the `structuredContent`, with a `text` block of the same JSON (as today):
     - an object answer as it is;
     - an array answer as `{ "items": [...] }` (GR13), plus `"next"` when the route sent `X-Next-After`, plus
       `"redacted"` when it sent `X-Redacted-Fields` (as an array of paths);
     - a binary answer as decision 6.
   - Any other status is an error result carrying the route's `ErrorResponse` (code, field, rule, suggestion).
   - **tools/list** lists a tool only when the caller could call it: `list_companies` for every authenticated caller
     (a caller with several companies and no `X-Company-Id` needs it to choose one); the other generic reads when
     `CheckRead` passes for the caller's company; declared endpoints by their authorization (decision 8): the operation
     permitted (GR12, GR14; a member operation by membership), or the command permitted. `describe_read` is listed with
     the generic reads. `execute_plan` is listed exactly when and as `simulate` is: always, with the `command` enum of
     the commands the caller may run (`McpTools.All`), so for a caller with no command the enum is left out (an empty enum
     is not valid for every provider) and every call is refused.

5. **[orchestrator] Uploads take the file as base64 in the arguments, with the REST size limits.**
   - **Why base64.** MCP has no other way for a client to give a tool a file (*MCP* above). A `resource_link` in the
     arguments would name a resource on a server we do not control. A side channel (a one-time upload URL the client
     PUTs to) would not be MCP and many MCP clients cannot make HTTP requests themselves.
   - **The declaration.** `EndpointContract` gains `Upload` (`EndpointUpload(string Field, long MaxBytes, Type? Form)`):
     the multipart file field, the largest file over REST, and the record of the other multipart fields. It gains
     `AgentWritable` (decision 8). The three upload routes are declared and mapped with `MapContract`:

     | Route | Operation id = tool | `Upload` (REST limit) | Form | Query | Authorized by |
     | --- | --- | --- | --- | --- | --- |
     | `POST /bank/statements` | `upload_bank_statement` | `file`, `BankServer.MaxStatementBytes` (50 MiB) | `UploadReasonForm(string? Reason)` | `StatementUploadQuery(bool? Simulate)` | `Command` `bank-statement.import` (the route's check today) |
     | `POST /files` | `upload_inbox_file` (route name renamed from `upload_file`) | `file`, `InboxLimits.MaxBytes` (25 MiB) | `UploadReasonForm` | none | `Operation` `files.upload` (`InboxServer.UploadOperation`, the route's check today) |
     | `POST /attachments/content` | `upload_attachment_content` | `file`, `AttachmentUploads.MaxBytes` (50 MiB) | none: the route reads only the file | none | `Operation` `attachment.upload` |

     The attachment route's answer, `UploadedContent` (`DocumentsServer.cs`, private today), becomes a public record
     and the contract's `Response`, so its schema is generated. Its `fileName` is the caller's own declared name as
     `AttachmentUploads.FileName` cleaned it (agent-redaction decision 8: visible); the agent passes it, with `sha256`,
     `length` and `mediaType`, to `attachment.add` (MP34).
   - **The bank route's refusal order changes for non-members.** Today it runs `ReadCallerAsync` (the read check)
     before its command check, so a caller who is not a member of the company gets the read refusal. Under
     `MapContract` the declared `Command` is checked first, so that caller gets the command access policy's refusal,
     exactly as `POST /commands/bank-statement.import` gives it; both are 403 and nothing is read. A member without the
     right gets the same refusal as today.

   - **The bank route is brought in line with the other two over REST.** Today it has no request-size metadata, so
     Kestrel's default (about 28.6 MiB) refuses larger bodies before the handler's 50 MB check, and it takes no
     upload slot. It gains `IRequestSizeLimitMetadata` of `MultipartUpload.RequestLimit(MaxStatementBytes)` and reads
     the file through `MultipartUpload` (temporary file first, then a slot), as the inbox and attachment routes do.
     A REST bank upload between 28.6 and 50 MiB is then accepted, as the route's own limit always said.
   - **The tool's input** is the form's and the query's members, plus `fileName` (string, 1–255 characters) and
     `content` (string, standard base64 with padding, RFC 4648 §4). The file part is sent with media type
     `application/octet-stream`; each route decides the media type from the bytes as today.
   - **A lower limit over MCP: 10 MiB of file.** The REST limits cannot be copied as they are. REST reads the form to a
     temporary file with no slot held and only then takes one of `MultipartUpload.MaxConcurrent` slots to buffer it
     (`MultipartUpload.cs`). Over MCP the SDK parses the whole JSON-RPC body into memory before any tool code runs, and
     the arguments are copied, decoded and re-encoded as multipart: several copies of the file per call, all before a
     slot, and for any authenticated caller, even one that may not upload. So:
     - `content`'s `maxLength` is 13 981 016 (4·⌈10 485 760/3⌉); a decoded file over 10 MiB is refused
       `contract.invalid-payload` (field `content`, rule `mcp-file-size`, arg `max` 10485760) before the route runs.
       Under 10 MiB the route's own limits never bite;
     - `/mcp`'s request size limit becomes 16 MiB, for `/mcp` only: the encoded maximum plus 20 % for the envelope and
       for escaping. A client whose JSON encoder escapes `+` as `\u002B` (the .NET default encoder does) turns one
       base64 character in 64 into six bytes, about 8 % more; one that escapes `/` as `\/` adds about 1.6 %;
     - **a large-request gate owned by the host** (`NewDay.Host`, `McpLargeRequestGate`), separate from the routes'
       upload slots and never sharing them:
       - it runs after authentication and authorization of `/mcp` (an anonymous body is refused before it is read)
         and before the SDK reads the body;
       - it applies to a request whose body is known or grown past 1 MiB: a `Content-Length` over 1 MiB, or a body
         without one once more than 1 MiB of it has been read (orchestrator ruling on the #633 gate, 9 Dec 2026: a small
         request streamed without a length never takes a slot and never gets `upload.busy`);
       - it has its own `SemaphoreSlim` of 2 slots in all and 1 per caller (the principal id). A request that finds
         no slot gets 503 `upload.busy` with `Retry-After: 10`, as REST;
       - while it holds a slot, the request's `MinRequestBodyDataRate` is 64 KiB/s after a 5-second grace, so a slow
         client cannot hold a slot by trickling a body (Kestrel ends the request);
       - the slot code moves to the host: Documents' `MultipartUpload` keeps its own slots for the routes. A tool call
         under the gate takes a route slot only after the body is parsed, always in that order and never the other
         way round, so the two cannot deadlock;
     - the 10 MiB is far above what an LLM-driven client can write into a call (*Known limits*); a larger file goes
       through REST;
     - **approved by Villem on 5 Dec 2026:** 10 MiB per file and 16 MiB per `/mcp` request over MCP, with the host gate
       (2 large requests in all, 1 per caller, and a minimum upload speed).
   - Content that is not valid base64 is refused `contract.invalid-payload` (field `content`, rule `base64`) before the
     route runs.
   - **Reasons.** An agent gives `reason` as over REST (`ProvenanceEnvelope.ReadUploadReason`); the tool description
     says so.
   - **What it does** is what the REST upload does, by the same handler: the bank upload imports (or simulates) one
     statement per statement in the file, the inbox upload receives the file (an agent's upload is an unauthenticated
     sender, IN107), the attachment upload stores the content.

6. **[orchestrator] Downloads and previews return the file as an embedded resource.**
   - `EndpointContract` gains `Binary` (`EndpointBinary(IReadOnlyList<string> MediaTypes)`): the 200 answer is bytes of
     one of these media types, with the file name in `Content-Disposition`. The generator writes that answer as
     `content: { "<type>": { schema: { type: string, format: binary } } }` in OpenAPI.
   - A binary answer becomes an MCP result with one `resource` content block `{ uri, mimeType, blob }` (the bytes in
     base64) and `structuredContent` `{ fileName, mediaType, length, sha256 }`. The `uri` is
     `newday:/{operationId}/{the route's path parameters joined by "/"}`. It names the file; the server offers no
     `resources/read`.
   - Declared and mapped with `MapContract`, each `AgentReadable`:

     | Route | Tool | Answer | Authorized by (the route's check today) |
     | --- | --- | --- | --- |
     | `GET /bank/payment-files/{fileId}` | `download_payment_file` | `Binary` (`application/xml`) | `Command` `payment-file.create` |
     | `GET /attachments/{id}/content` | `get_attachment_content` | `Binary` (the media types attachments allow) | `Operation` `documents.read`, a new member operation |
     | `POST /documents/{documentType}/{number}/preview` | `preview_document` | `Binary` (`application/pdf`, `text/html`: the body's `format`) | `Operation` `documents.preview`, in the scope `documents.write`; with a `templateCode` the route still also requires `documents.admin`, as today |
     | `GET /documents/{documentType}/{number}` | `get_document_status` | JSON: a new record `DocumentStatusResponse` with exactly the members today's hand-built `JsonObject` writes (`DocumentsServer.cs`), so its schema is generated | `Operation` `documents.read` |

     Today the status and content routes check read access (membership, `ContractEndpoints.ReadCallerAsync`) and the
     preview route checks the scope `documents.write`, or `documents.admin` for a template code
     (`DocumentsServer.MissingScope`). The declarations say the same with the existing forms:
     - `documents.read` joins `MemberOperations` (`ScopeCatalog.cs`): permitted to any member and to an agent acting
       for one, as `home.read` and `system.read` are;
     - `documents.preview` joins the `documents.write` scope's patterns in `ScopeCatalog`;
     - the `documents.admin` check for a template code stays in the route. A tool cannot express a condition on its
       arguments, so the tool is listed with `documents.write`, and a call with a template code without
       `documents.admin` gets the route's `auth.missing-scope`. The tool description says so.

   - No new size limit: stored content was capped at upload, and rendered PDFs and payment files are built by the
     system. *Known limits* names the large-PDF case.
   - **Untrusted content stays with people.** `get_attachment_content` serves only `Rendered` attachments to an MCP
     caller; any other gives `read.untrusted-content` (agent-redaction decision 9). `GET /inbox/{itemId}/content` is
     always untrusted, so it has no tool: it is on the allow-list (decision 9).

7. **[orchestrator] `preview_report` becomes a tool, and `execute_plan` gets its tool.** `POST /reports/preview`
   (`preview_report`) runs a report definition without saving it: a read a person does in the report designer. It
   becomes `AgentReadable` (operation `reporting.read`, as declared). GR6 and GR22 say it is not a tool; they change
   (*Changes to other specs*).

   **`execute_plan`.** `POST /plans` executes a plan atomically; the web's *Each* actions
   use it (operations-web). Its tool takes `PlanRequest`, like `simulate`, with the same `command` enum and provenance
   envelope, and calls `CommandGateway.RunPlanAsync(..., ExecutionMode.Execute)`, the same call the REST route makes.
   Not read-only. Its description says: "Executes and commits every step or none. Simulate the same plan first."

8. **[orchestrator] `EndpointContract` grows by four init members, all optional.**

   | Member | Type | Meaning |
   | --- | --- | --- |
   | `Upload` | `EndpointUpload?` | The route takes a multipart file (decision 5) |
   | `Binary` | `EndpointBinary?` | The 200 answer is a file (decision 6) |
   | `AgentWritable` | `bool` | The route changes state only through commands it runs with `CommandGateway` (or the kernel with the caller's context); it becomes an MCP tool with `readOnlyHint` false |
   | `Command` | `string?` | The command whose permission the route checks (`ICommandAccessPolicy.Check`), for routes authorized by a command rather than a route operation; `MapContract` checks it once, like `Operation` |

   New catalog problems (`ModuleCatalogException`, as GR5):
   - `AgentReadable` and `AgentWritable` both set;
   - `AgentWritable` on a method other than `POST`;
   - `AgentReadable` or `AgentWritable` without exactly one of `Operation` and `Command` (GR5's "`AgentReadable`
     without `Operation`" becomes "without one of `Operation` and `Command`");
   - `Command` naming no registered command;
   - `Upload` on a method other than `POST`, with `MaxBytes` ≤ 0, or with `Request` also set (a multipart route has no
     JSON body);
   - `Upload` whose form or query has a member named `fileName` or `content`;
   - `Binary` with `Response` also set, or with no media type.

9. **[orchestrator] The allow-list, with reasons.** `McpParity.AllowList` holds exactly these at the start; each needs
   a reason, and adding one needs a reason a reviewer accepts:

   | Method and path | Reason |
   | --- | --- |
   | `GET /` | Service description for humans; no tenant data |
   | `GET /health`, `GET /alive` | Health checks (`MapDefaultEndpoints`); no tenant data |
   | `GET /openapi/v1.json`, `GET /contracts/openapi.json` | The REST description. MCP's description of itself is `tools/list` |
   | `GET /contracts` | UI metadata. Its command part is `tools/list` (with schemas and descriptions); its read part is the fixed tool `describe_read`. Listed here once, because no single tool returns the whole document |
   | `GET /views` | Screen layouts of the web app; no data. An agent reads data with `query` and `get_record` |
   | `GET /me/commands` | The commands and route operations the caller may use; for MCP that is `tools/list`, filtered by the same checks (U60) |
   | `GET /inbox/{itemId}/content` | Untrusted content: always refused to MCP callers (agent-redaction decision 9) |
   | `POST /mcp/` (the stateless transport maps only `POST`; a trailing slash is ignored when matching) | The MCP endpoint itself |
   | `/connect/authorize`, `/connect/token`, `/connect/endsession`, `/.well-known/oauth-protected-resource` (and `/{**resource}`), `/account/sign-in` (GET, POST), `/account/sign-in/microsoft`, `/account/invitation`, `/api/identity/me` (each as far as it is a route endpoint in the identity host) | OAuth and sign-in protocol routes: how a client gets a token, not something a signed-in caller does |
   | `POST /api/identity/invitations/{invitationId}/link` | Person-only by rule (`InvitationLinkEndpoint` refuses non-persons); a link to sign in is not an agent's to issue |
   | `/_fake-entra/...` | Development and Testing only; not served in Production |

   Static web files, and protocol paths that OpenIddict or the OIDC handler serve as middleware (`/connect/revocation`,
   `/signin-entra`), are not route endpoints and are not checked.

10. **[orchestrator] Tool names and the order of tools.** Names follow `^[a-z0-9_]{1,64}$` and are unique across
    commands, generic reads, declared endpoints and the fixed tools. Generic tool names have no module prefix; a command
    tool always has one (`toy_open_account`), so they cannot collide, and the generator checks it. `tools/list` order:
    the command tools, `simulate`, `explain`, `execute_plan`, the declared endpoint tools in module order (GR8), then the
    generic read tools in the table order of decision 3. Tool names never change between hosts.

11. **[orchestrator] The command tool count is not solved here.** 260 command tools already exceed some clients'
    per-request caps. Grouping commands (one tool per module, or by scope) changes the command contract every agent uses
    and is its own decision; this spec adds 19 tools (8 generic reads, `execute_plan`, `preview_report`, 2 VAT period
    reads, 4 file reads, 3 uploads) and records a follow-up issue (*Not in this spec*).

12. **[orchestrator] Provider-safe and generated, never hand-written.** Every new tool's input schema is generated from
    its record (`SchemaGenerator`) and reduced with `McpToolSchema.ProviderSafe`; the enums are added by the generator
    from the catalog. A map member (`params`) is `{ type: object, additionalProperties: { type: array, items: { type:
    string } } }`. `content`'s `maxLength` survives (an allowed keyword). No tool's description or schema is written
    by hand outside its declaration (`ReadRoute`, `EndpointContract`, `PlanRequest`).

## Model

### Kernel.Abstractions (`EndpointContracts.cs`)

```csharp
public sealed record EndpointUpload(string Field, long MaxBytes, Type? Form);
public sealed record EndpointBinary(IReadOnlyList<string> MediaTypes);
// EndpointContract gains (init-only, defaults null/false):
public EndpointUpload? Upload { get; init; }
public EndpointBinary? Binary { get; init; }
public bool AgentWritable { get; init; }
public string? Command { get; init; }
```

### Contracts

- `ReadRoute`, `ReadRoutes.All` and the input records of decision 3; `MapRead`; `OpenApiDocument` generates the read
  paths from `ReadRoutes.All` (decision 3).
- `describe_read` in `McpHandlers` and `McpTools` (decision 3).
- `RouteToolCalls` (generalised `EndpointToolCalls`): builds the request from a tool's input (path, query, `params`,
  JSON body, or multipart body from `fileName` and `content`), runs the route, and turns the answer into a result
  (decision 4, 6).
- `McpTools.All` gains `execute_plan`, the generic read tools and the upload and download endpoint tools, in decision
  10's order.
- `McpParity.AllowList` (decision 9) and `McpParity.Check(IEnumerable<RouteEndpoint>, ContractSet)` returning the
  problems MP100 asserts.
- `McpHandlers.CallToolAsync` dispatches generic read tools and `execute_plan`.

### Modules and host

- Banking: `POST /bank/statements` and `GET /bank/payment-files/{fileId}` declared (`BankEndpoints`) and mapped with
  `MapContract`; the handlers stay.
- Documents: the attachment upload and content, the document status and preview declared and mapped with
  `MapContract`; Inbox: `POST /files` declared (`upload_inbox_file`) and mapped with `MapContract`; `GET
  /inbox/{itemId}/content` stays hand-mapped and is allow-listed. Its REST behaviour is unchanged.
- TaxReturns: `GET /vat/periods` (`list_tax_periods`) and `GET /vat/periods/{returnCode}/{periodStart}`
  (`get_tax_period`) declared with `Operation` `reporting.read`, `AgentReadable`, answers `IReadOnlyList<TaxPeriodRow>`
  and the period record (the records `TaxReturnReader` returns today), mapped with `MapContract`. GR23's follow-up list
  of undeclared module routes is then empty.
- Host: `/mcp`'s request size limit and `McpLargeRequestGate` (decision 5); `MemberOperations` gains
  `documents.read`, and the `documents.write` scope gains the operation `documents.preview` (decision 6).
- Banking: the statement upload route's size metadata and `MultipartUpload` reading (decision 5).
- Documents: `DocumentStatusResponse` (decision 6); `UploadedContent` public (decision 5).
- Reporting: `ReportingEndpoints.Preview` gains `AgentReadable`.

### Errors

| Code | When | Field | Rule |
| --- | --- | --- | --- |
| `contract.invalid-payload` (existing) | `content` is not valid base64; the decoded file is over 10 MiB; `fileName` empty or over 255 characters; a reserved `params` key | `content`, `content`, `fileName`, `params.{key}` | `base64`, `mcp-file-size` (arg `max`), `file-name`, `reserved-parameter` |
| `upload.busy` (existing) | More large `/mcp` requests at once than the gate allows | none | as REST |
| `read.untrusted-content` (agent-redaction) | `get_attachment_content` on a non-rendered attachment | `id` | `content-shown-to-persons` |
| Every route's own codes | unchanged: `query.not-found`, `query.invalid-paging`, `query.invalid-sort`, `query.unknown-filter`, `read.too-many-rows`, `bank-file.unreadable`, `files.too-large`, `attachment.too-large`, `upload.busy`, `auth.*`, ... | as the route | as the route |

No new code is needed: a tool fails exactly as its route does.

## Givens

**G-READ**: the demo company A (`EstonianDemoCompany`) with its demo customers (Põhja Puit OÜ among them, ADR 0008
item 8), SI-1 434.00 posted 5 Nov (and its rendered PDF attachment R-1), and agent-redaction's G-BANK (whose customer
C has SI-1 and SI-2) and G-INBOX. **P**: the accountant on REST. **G**: P's MCP agent with the
Bookkeeping agent set and `reporting.read`, which may run `bank-statement.import`, use `files.upload` and
`attachment.upload`, and (a test-only grant, as agent-redaction AR52) read bank payment files. **G-0**: an MCP agent of P whose permission set allows no command and no scope (it still reads company A, as P's
agent: reads need membership only). S1's camt.053 file is `S1.xml` (as
bank.md B100).

## Scenarios

### 1. The tool list

| # | Given | When | Then |
| --- | --- | --- | --- |
| MP1 | The shipped catalog | `ToMcpTools()`; `contracts/mcp-tools.json` | After the command tools: `simulate`, `explain`, `execute_plan`, the declared endpoint tools in module order (including `upload_bank_statement`, `download_payment_file`, `upload_inbox_file`, `upload_attachment_content`, `get_attachment_content`, `get_document_status`, `preview_document`, `list_tax_periods`, `get_tax_period`, `get_tax_first_period_change`, the six report tools (with `preview_report`), `get_key_figures`, `planning_plan`, `get_system_modules`), then `list_companies`, `get_queue`, `query`, `get_record`, `lookup`, `get_principal`, `get_history`, `search` (#122), `get_approval` (#116), `describe_read`. Names unique and provider-safe; the checked-in file equals the generated one |
| MP2 | The shipped catalog | Read `query`'s and `get_record`'s input schemas | `query`: `name` (enum of the 97 company-scoped query names, `/contracts` order), `params`, `q`, `sort`, `limit` (1–500), `after`; `required` [`name`]. `get_record`: `entity` (enum of the 62 entities), `id`; both required. Every schema passes `ProviderSafe` unchanged. Annotations: read-only, not destructive, idempotent, closed-world |
| MP3 | The shipped catalog | Read `upload_bank_statement` | Input `fileName`, `content` (`maxLength` 13 981 016, 4·⌈10 485 760/3⌉), `reason`, `simulate`; `required` [`fileName`, `content`]. Not read-only, not destructive, idempotent (a file already imported is a duplicate, B12) |
| MP4 | G; then G-0; then a caller with two companies and no `X-Company-Id` | `tools/list` | G: every tool of MP1 its permissions allow, including the generic reads and the three uploads. G-0: exactly the tools it can call: `simulate`, `explain`, `execute_plan` (no `command` enum: it is left out when the caller may run no command, as `simulate` does today), the declared tools of member operations in catalog order (`get_attachment_content`, `get_document_status`, `get_key_figures`, `planning_plan` (a member-operation tool through `home.read`), `get_system_modules`), then `list_companies`, `get_queue`, `query`, `get_record`, `lookup`, `get_principal`, `get_history`, `search` (#122), `get_approval` (#116), `describe_read`; no command tool, no upload, no `preview_document`, no report or VAT tool. The third: `list_companies` listed, the company-scoped reads and member-operation tools not |
| MP5 | A tenant with a custom field on customers (custom-fields) | `tools/list`; `describe_read` `record` `customer` | `get_record`'s `entity` enum and `describe_read`'s answer are the tenant's view: the custom field is a field of `customer`, as in that tenant's `/contracts` |

### 2. Reads

| # | Given | When | Then |
| --- | --- | --- | --- |
| MP10 | G-READ | P: `GET /queries/bank-entry.list?bankAccount=LHV&limit=2`; G: `query` {name: `bank-entry.list`, params: {bankAccount: [LHV]}, limit: 2} | G's `structuredContent` is `{ items, next, redacted }`: `items` deep equals P's two rows after agent-redaction's projection (AR101), `next` equals P's `X-Next-After`, `redacted` [`counterpartyName`, `remittanceText`] |
| MP11 | MP10 | G: `query` with `after` = MP10's `next` | The next two rows; no `next` (last page) |
| MP12 | G-READ | G: `query` `bank-entry.list` with `params` {bookingDateFrom: [2026-11-11]}, `sort` `-amount`; then `limit` 501; then `params` {colour: [red]}; then `name` `no.such` | L2 (124.00), L4 (−2.50), L3 (−1000.00), by amount descending; then an error result `query.invalid-paging` (field `limit`); `query.unknown-filter` (`colour`); `query.not-found` (`name`), exactly as `GET /queries/...` answers the same parameters |
| MP13 | G-READ | G: `get_record` `bank-entry` L2; `get_record` `customer` C; `get_record` `customer` with an unknown id | L2 as agent-redaction AR11 (with `redacted`); C's record deep equal to P's REST answer (nothing redacted); the route's not-found error |
| MP14 | G-READ | G: `lookup` {entity: `customer`, q: `Põh`}; `lookup` {entity: `open-item`, params: {partyId: [C's id]}}; `query` with `params` {limit: [5]} | The first contains Põhja Puit OÜ and deep equals `GET /lookup/customer?q=Põh` as P gets it; the second deep equals the filtered REST lookup (lookups hold no untrusted text); the third `contract.invalid-payload` (field `params.limit`, rule `reserved-parameter`) |
| MP15 | G-READ | G: `describe_read` {kind: `query`, name: `bank-entry.list`} | The `queries[]` entry of `/contracts` for G (agent-redaction AR2: untrusted columns flagged and left out of `search`) |
| MP16 | G-READ, a pending approval for P | G: `get_queue`; `list_companies`; `get_principal` P's id; `get_history` {category: `bank.entry`, key: L2's key} | Each deep equals the REST answer to G's agent token (the queue item; company A; P's display name; L2's history with the payload redacted as AR18) |
| MP16a | provenance-and-activity-log PV-series givens | P-MCP (agent-redaction's reader, identity host): `query` `activity.list`; `get_history` of a record whose command had a reason | Reasons and source labels null and in `redacted`, as agent-redaction AR62 |
| MP17 | G-READ | G: `run_report` TB November (GR25) | Unchanged from GR25: the declared tools keep working through `RouteToolCalls` |

### 3. Authorization is the route's

| # | Given | When | Then |
| --- | --- | --- | --- |
| MP20 | G-0 (no membership in company B); G's token with company B in `X-Company-Id` | `query` `customer.list`; `get_record` `customer` C | Error results with the read policy's refusal (`auth.not-permitted` or the membership code), as `GET /queries/customer.list` gives the same caller; the handler read nothing |
| MP21 | G without `reporting.read` | `list_tax_periods` | Error result `auth.missing-scope` (rule `reporting.read`); the tool is not in G's `tools/list` |
| MP22 | G without permission to run `bank-statement.import` | `upload_bank_statement` | Not listed; called anyway: the command access policy's refusal, before the content is decoded (as GR32: a refused agent learns nothing about its arguments) |

### 4. Uploads

| # | Given | When | Then |
| --- | --- | --- | --- |
| MP30 | LHV, no S1 | G: `upload_bank_statement` {fileName: `S1.xml`, content: base64 of S1.xml, reason: "November statement", simulate: true} | A result deep equal to P's `POST /bank/statements?simulate=true` with the same file and reason, after agent-redaction's projection (AR17): one statement, four preview lines, names and texts null, `redacted` listing them. Nothing written |
| MP31 | MP30 | The same without `simulate` | S1 imported as B10, the audit names G and the reason; the result as P's REST answer, redacted. The same call again: the duplicate answer of B12 |
| MP32 | — | G: `upload_bank_statement` with `content` `@@notbase64`; with `fileName` ""; with a valid file of 10 MiB + 1 byte | `contract.invalid-payload` (field `content`, rule `base64`); `contract.invalid-payload` (field `fileName`, rule `file-name`); `contract.invalid-payload` (field `content`, rule `mcp-file-size`, arg `max` 10485760). Nothing written. Over REST, a 40 MiB statement is accepted by the route and a 50 MiB + 1 byte one refused `bank-file.unreadable` (decision 5: the bank route's limit now holds) |
| MP33 | — | G: `upload_inbox_file` {fileName: `P1.pdf`, content, reason}; then the same bytes again | The item is received as IN107 (an agent's upload: unauthenticated sender); the second answer is the route's duplicate answer: 200 `FileUploadResponse` with `duplicate` true (`InboxServer.cs`), the same item id. A caller without `files.upload`: the operation's refusal, before the content is decoded |
| MP34 | PI-1 | G: `upload_attachment_content` {fileName: `leping 1.pdf`, content: a 1 KiB PDF}; then `attachment_add` with the answer's `sha256`, `length`, `fileName`, `mediaType` and record PI-1 | The same answer as REST (`UploadedContent`: sha256, length, media type, the cleaned file name, `duplicate`); the input has no other form field. `attachment.add` links it to PI-1 as over REST |
| MP35 | Two large `/mcp` requests of other callers in progress | G: `upload_inbox_file` with a 2 MiB file; then `tools/list` | The upload: 503 `upload.busy` with `Retry-After: 10`, as REST; the small `tools/list` request is not held |
| MP37 | One large `/mcp` request of G in progress, no other | G: a second `upload_inbox_file` with a 2 MiB file; another caller: the same | G's: 503 `upload.busy` (one per caller); the other caller's runs |
| MP38 | — | A client sends a 12 MiB `/mcp` body at 1 KiB/s; an anonymous client sends a 12 MiB body | The first is ended by the body data rate after the grace and its gate slot is free again; the second is refused 401 before its body is read and takes no slot |
| MP39 | All route upload slots (`MultipartUpload`) held by REST uploads | G: `upload_inbox_file` with a 2 MiB file | The gate admits it; the route answers `upload.busy` as REST; the gate slot is released (no deadlock, nothing held) |
| MP36 | — | An MCP request whose body is larger than 16 MiB | Refused by the transport (413) before any tool runs; no other route's limit changes |

### 5. Downloads and previews

| # | Given | When | Then |
| --- | --- | --- | --- |
| MP40 | B50's payment file F | G: `download_payment_file` {fileId: F} | One `resource` block: `uri` `newday:/download_payment_file/{F}`, `mimeType` `application/xml`, `blob` = base64 of exactly the bytes `GET /bank/payment-files/{F}` returns; `structuredContent` {fileName (as `Content-Disposition`), mediaType, length, sha256}. A cancelled file: the route's 409 refusal |
| MP41 | SI-1 posted; G with `documents.write` | G: `preview_document` {documentType: `sales-invoice`, number: `SI-1`}; the same with `format` `html`; with a `templateCode`; `get_document_status` the same | A PDF resource whose bytes equal the REST preview's; an HTML resource (`text/html`) equal to REST's; `auth.missing-scope` (rule `documents.admin`), as REST; the status object (`DocumentStatusResponse`) deep equal to REST. G-0: no `preview_document` in its list, and a call is refused `auth.missing-scope` |
| MP42 | R-1, U-1 (agent-redaction G-INBOX) | G: `get_attachment_content` R-1; then U-1 | R-1: the PDF as a resource. U-1: `read.untrusted-content` (field `id`, arg `source` upload) |
| MP43 | — | G: `tools/list` | No tool for `GET /inbox/{itemId}/content` |

### 6. Plans

| # | Given | When | Then |
| --- | --- | --- | --- |
| MP50 | G-READ | G: `simulate` a two-step plan (`customer.create` D, `sales.create-order` for D) with a reason; then `execute_plan` with the same plan | The simulation's events and numbers; `execute_plan` commits exactly those, as `POST /plans` would; a refused step refuses the plan and nothing is written. Executing the same `planId` again returns the stored result |

### 7. Parity

| # | Given | When | Then |
| --- | --- | --- | --- |
| MP60 | The shipped host (Testing, TestServer, no database) | `McpParity.Check` over the host's route endpoints | No problem: every route is a command route, a `ReadRoutes` route, a declared tool route, or an allow-list entry, and every allow-list entry matches a route |
| MP61 | A toy hosted module mapping `GET /toy/report` with `MapContract` of a contract that is not `AgentReadable` | Check | One problem naming `GET /toy/report`: "no MCP counterpart; declare it AgentReadable or AgentWritable, or add it to McpParity.AllowList with a reason" |
| MP62 | A toy module mapping `GET /toy/raw` with `MapGet` | Check | A problem for `GET /toy/raw` (and GR15's drift problem) |
| MP63 | An allow-list entry `GET /toy/gone` with no route; an entry with an empty reason | Check | One problem per entry: stale, and reason missing |
| MP64 | GR29's unchecked route (agent-readable, mapped by hand) | Check | A problem: a tool route must be mapped with `MapContract` (GR30) |
| MP65 | The identity host (as the identity tests start it) | Check with the `IdentityHost` entries | No problem; every `IdentityHost` entry matches a route |

## Architecture and property tests

| # | Rule |
| --- | --- |
| MP100 | **Parity** (`tests/NewDay.Host.Tests/McpParityTests.cs`, MP60–MP64): the shipped host has no parity problem. Runs in fast CI with the contract tests |
| MP101 | **Same answer, both surfaces.** For every generic read tool and every declared tool, over the G-READ world: the tool's structured content (with `items`, `next`, `redacted` unwrapped) deep equals the REST answer to the same route for the same caller; an error result carries the same code, field and rule as the REST refusal and the same HTTP status in its `ErrorResponse` |
| MP102 | **Provider-safe.** Every tool's `inputSchema` uses only `McpToolSchema.AllowedKeywords` at every level, has `type: object` and `additionalProperties: false` at the top, and its name matches `^[a-z0-9_]{1,64}$`. Names are unique |
| MP103 | **No hand-written tool.** Every tool in `contracts/mcp-tools.json` comes from a command contract, `PlanRequest` (`simulate`, `execute_plan`), `McpExplainInput` (`explain`), `DescribeReadInput` (`describe_read`), a `ReadRoute` or an `EndpointContract`. Each `ReadRoute`'s REST route is mapped with `MapRead` (its template and name are the declaration's) |
| MP104 | **Uploads round-trip.** For random files up to 64 KiB and random valid form values: the tool's request to the route has the same multipart file bytes, file name and form fields as a REST request built from the same values, and the answers are equal |
| MP105 | **Downloads round-trip.** For every binary route and random stored contents: `base64decode(blob)` equals the REST body; `length` and `sha256` describe it |
| MP106 | **Redaction holds on MCP.** agent-redaction AR100 runs with every MCP tool in its sweep (P-MCP and G) |
| MP107 | **Read records and routes agree.** For each `ReadRoute`: every member of its input record, sent alone with a valid target, is accepted by the route (no `query.unknown-filter` or invalid-payload naming it); every fixed parameter the route parses is a member; every `params` key equal to a member or path parameter is refused `reserved-parameter` |

## Labels (en / et)

MCP tool titles and descriptions are in English, the base language, as every tool's are today; `describe_read` returns
the labels of the read metadata in both languages.

| Key | en | et |
| --- | --- | --- |
| tool `query` title | Query a list | Päring nimekirjast |
| tool `query` description | Reads one page of a list (name from `describe_read` or the enum), with its filters in `params`, `q` to search, `sort`, `limit` (at most 500) and `after` for the next page. Call `describe_read` first to learn a list's filters. Members listed in `redacted` hold text from outside the company and are hidden from agents. | — |
| tool `get_record` title | Read a record | Kirje lugemine |
| tool `lookup` title | Look up values | Väärtuste otsing |
| tool `describe_read` title | Describe a list, record or lookup | Nimekirja, kirje või otsingu kirjeldus |
| tool `get_history` title | Record history | Kirje ajalugu |
| tool `execute_plan` title | Execute a plan | Plaani täitmine |
| tool `upload_bank_statement` title | Upload a bank statement | Pangaväljavõtte üleslaadimine |
| tool `upload_inbox_file` title | Upload a file to the inbox | Faili üleslaadimine postkasti |
| tool `upload_attachment_content` title | Upload an attachment's content | Manuse sisu üleslaadimine |
| upload description note | Send the file's bytes in `content` as standard base64; at most 10 MiB before encoding (larger files through REST). Give a reason. | — |
| tool `download_payment_file` title | Download a payment file | Maksefaili allalaadimine |
| tool `get_attachment_content` title | Attachment content | Manuse sisu |
| tool `preview_document` title | Preview a document | Dokumendi eelvaade |
| tool `get_document_status` title | Document status | Dokumendi olek |
| tool `list_tax_periods` title | Tax periods | Maksuperioodid |
| tool `get_tax_period` title | Tax period | Maksuperiood |
| `contract.invalid-payload` (`base64`) | The file content is not valid base64. | Faili sisu ei ole kehtiv base64. |
| `contract.invalid-payload` (`file-name`) | Give a file name of 1 to 255 characters. | Sisesta failinimi pikkusega 1 kuni 255 märki. |
| `contract.invalid-payload` (`mcp-file-size`) | The file is larger than {max} bytes, the limit over MCP. Upload larger files through the REST API. | Fail on suurem kui {max} baiti, MCP kaudu lubatud piir. Suuremad failid laadi üles REST API kaudu. |
| `contract.invalid-payload` (`reserved-parameter`) | `{key}` is a parameter of the tool itself; give it outside `params`. | `{key}` on tööriista enda parameeter; anna see väljaspool `params`-i. |

The Estonian titles are for the web's reference pages and `describe_read`; MCP clients get the English ones.

## Changes to other specs

- **generated-module-routes.md**:
  - *The declaration*: `EndpointContract` gains `Upload`, `Binary`, `AgentWritable` and `Command` (decision 8), with
    the new catalog problems. GR5's list grows by these; its "`AgentReadable` without `Operation`" becomes "without one
    of `Operation` and `Command`".
  - GR6, GR8 and GR22 say the declared tools come right after `explain`. They now come after `execute_plan` (decision
    10), and GR22's "after `explain`: `list_reports` ..." becomes "among the declared endpoint tools, in module order".
    GR6's and GR22's "never `preview_report`" / "no `preview_report`" become "`preview_report` is a read tool"
    (decision 7).
  - **Approved tests that change** (the implementation PR needs `villem-approved` for them, process.md *Approved
    tests*):
    - the GR5, GR6, GR8 and GR22 tests (tool order, `preview_report` a tool, GR5's authorization rule);
    - `tests/NewDay.Contracts.Tests/McpServerTests.cs` lines 33 and 64 (the tool list, I4: `execute_plan` and the
      generic reads join it);
    - `tests/NewDay.Host.Tests/Identity/ContractSurfaceTests.cs` line 39 (the accountant's agent's tool list);
    - `tests/NewDay.Contracts.Tests/ModuleRouteServingTests.cs` line 265 (GR14's toy tool list);
    - `tests/NewDay.Host.Tests/SystemModulesHostTests.cs` line 515 (`MemberOperations.All` gains `documents.read`);
    - the toy snapshot `tests/NewDay.Contracts.Tests/Snapshots/toy/openapi.json` and `contracts/openapi.json`
      (`run_query` becomes `query`; the new declared paths) and `contracts/mcp-tools.json`.
  - GR23: the follow-up list of undeclared module routes is empty after this spec.
  - GR28 concerns the web's `openapi.ts`, which carries only declared paths; it is unchanged, and the new declared
    module routes (uploads, downloads, documents, VAT periods) join it and `contracts/openapi.json`. The generic read
    routes are in `contracts/openapi.json` today, written by hand (`OpenApiDocument.AddReadPaths`); they stay there,
    generated from `ReadRoutes.All` (decision 3).
- **file-upload.md**: the attachment upload is also the MCP tool `upload_attachment_content` (decision 5), with a
  10 MiB cap over MCP; attachment content for MCP callers follows agent-redaction decision 9.
- **slice-3/bank.md**, B99 and bank-web: `POST /bank/statements` takes files up to its stated 50 MB over REST (size
  metadata and `MultipartUpload`, decision 5), and refuses `upload.busy` when the upload slots are taken.
- **slice-3/bank.md**, *File drop*: "A person uploads the file (`POST /bank/statements` ...)" gains "or an agent with
  `bank-statement.import` through the MCP tool `upload_bank_statement`, by the same handler".
- **system-modules.md** / ADR 0031: `MemberOperations` gains `documents.read` (decision 6).
- **slice-2/documents.md** (D42, D43, the preview): the routes are declared with the operations of decision 6; their
  REST checks are unchanged.
- **slice-4/inbox-hand-on.md**, IN107: the agent's upload may come through `upload_inbox_file`; `POST /files`'s route
  name becomes `upload_inbox_file`.
- **ADR 0008**: the read surface gets MCP tools (amends its "REST only" read surface); item 7 stands.
- **docs/system**: `components/Contracts.md` (`ReadRoutes`, `RouteToolCalls`, the tool order, `McpParity`),
  `components/Kernel.md` (`EndpointContract` members), `components/Banking.md`, `components/Documents.md`,
  `components/TaxReturns.md` (declared routes), `architecture.md` *Generated contracts*, and the generated reference
  (`python3 tools/system-docs.py generate`).
- **Design doc**: no decision changes. The *Agent and tool layer* list could gain "file tools: uploads as base64
  arguments, downloads as embedded resources"; the orchestrator proposes it in the PR rather than editing the doc.

## Known limits

- **Large files and LLM clients.** A model cannot write megabytes of base64 into a tool call; the upload tools are
  useful to agents with the file's bytes in a program (code execution, scripts). Over MCP a file is at most 10 MiB;
  a larger one goes through REST.
- **Large downloads.** A preview or download of many megabytes is one MCP message. Rendered documents and payment
  files are small today; a size cap on MCP downloads waits for a real case.
- **Per-target schemas are not in the tool.** A query's filters are learned from `describe_read`, not validated by the
  client against the tool schema. The route validates them and refuses unknown filters (`query.unknown-filter`).
- **The command tool count** (decision 11).
- **A person on MCP is still a person for command checks** (agent-redaction *Known limits*).
- **`resource` URIs are names only.** The server offers no `resources/list` or `resources/read`.

## Not in this spec

- Grouping the command tools to fit clients' per-request caps: a follow-up issue (decision 11).
- MCP resources (`resources/list`, subscriptions) and MCP prompts.
- An MCP form of the web's screen layouts (`/views`) and of the whole `/contracts` document.
- Uploads larger than the REST limits, resumable uploads.
- Agents reading inbound document content: not until a structured extraction step exists (Villem, 5 Dec 2026;
  agent-redaction decision 9).

## Review rulings

`code-reviewer` reviewed both specs at 02c330a0. Findings on this spec and how each was resolved:

| # | Finding | Resolution |
| --- | --- | --- |
| 7 | MCP upload memory model is weaker than REST's (DoS) | Fixed: 10 MiB of file over MCP (`mcp-file-size`), `/mcp` limit 16 MiB, a gate before the SDK reads large bodies (`upload.busy`), `maxLength` 13 981 016; "REST limits" no longer claimed. Approved by Villem on 5 Dec 2026 (*Villem's answers* 1) |
| 8 | Inbox upload is authorized by `files.upload`; bank route has no size metadata or slot | Fixed: `Operation files.upload`; the bank route gains size metadata and `MultipartUpload` (a stated REST change); MP32, MP33, MP35 corrected |
| 9 | Document and attachment routes have no operation; status is a `JsonObject`; preview may be HTML | `DocumentStatusResponse` record; preview lists both media types. The first ruling (a `ReadAccess` form) was replaced in round 2 (M10) |
| 10 | Route enumeration incomplete and partly stale | Fixed: a fixed-tool category for `/explain`; `preview_report` becomes a tool (amends GR6/GR22); `/health` and `/alive` allow-listed; middleware paths removed; entries carry where they are mapped and the stale check runs per host (MP65) |
| 11 | Cross-spec ordering | Fixed: MP13 and MP106 own the MCP `get_record` redaction case |
| 19 | MP12 order wrong | Fixed: L2, L4, L3 |
| 20 | MP14 search term matched nothing | Fixed: demo customer Põhja Puit OÜ with `q=Põh` |
| 21 | Input records duplicate parsed parameters; reserved `params` keys | Fixed: reserved keys refused (`reserved-parameter`); MP107 checks records and routes agree; the `run_query` → `query` rename stated. Ruling: the records stay, as the typed description of the fixed parameters the tool schema needs; MP107 keeps them honest |
| 22 | `list_companies` hidden from the caller who needs it; `/mcp` limit margin | Fixed: `list_companies` listed for any authenticated caller; the limit has a 15 % margin |

## Villem's answers

Villem answered on 5 Dec 2026, each as recommended:

1. **MCP upload cap (security).** 10 MiB per file over MCP (REST keeps 25/50 MiB) and a 16 MiB `/mcp` body limit, with
   the host's large-request gate: 2 large requests in all, 1 per caller, and a minimum upload speed (decision 5).
   Approved by Villem on 5 Dec 2026.
2. **E-invoice proposals by agents (product).** Agents propose from typed signals only and leave what they cannot place
   to a person; structured line extraction is a follow-up (agent-redaction *Villem's answers* 3). Approved by Villem on
   5 Dec 2026.

The other answers this spec relies on (untrusted text for people on the web only, no raw inbound documents for agents,
outside identifiers visible) are recorded in agent-redaction.

### Left for the implementation PR

1. **Approved tests.** The list in *Changes to other specs* (GR5, GR6, GR8, GR22, the MCP tool-list tests, the member
   operations test, the OpenAPI snapshots); the implementation PR needs `villem-approved`. Recommendation: approve.
2. **Command tool count.** 260 command tools exceed some clients' caps; grouping them is a follow-up issue, not this
   spec. Recommendation: open it after #578 lands.

### Round 2 (PR #580 at c0a7d3e7)

The coordinator relayed the second review: 1 blocker, 14 majors and 12 minors across both specs. The findings on this
spec, each checked against the code on main:

| # | Finding | Resolution |
| --- | --- | --- |
| M7 | Approved-test list incomplete | Fixed: *Changes to other specs* lists McpServerTests 33 and 64, Host ContractSurfaceTests 39, ModuleRouteServingTests 265, SystemModulesHostTests 515, the toy and shipped `openapi.json` and `mcp-tools.json` |
| M8 | Read paths in OpenAPI are a second, hand-written definition; GR28 claim wrong | Fixed: `AddReadPaths` and the history path are generated from `ReadRoutes.All`; `run_query` becomes `query` in `openapi.json`; the GR28 bullet corrected (the read routes are in `contracts/openapi.json` today; GR28 is about the web's `openapi.ts`) |
| M9 | `describe_read` is not a route | Fixed: a fixed tool like `explain`, with no route; `/contracts` stays allow-listed once; `ReadRoutes` has seven routes |
| M10 | `preview_document` needs `documents.write` (`documents.admin` with a template); `ReadAccess` is a needless new form; MP4 wrong for G-0 | Fixed: no `ReadAccess`. Status and attachment content use a new member operation `documents.read`; preview uses operation `documents.preview` in the `documents.write` scope; the template's `documents.admin` check stays in the route (MP41). GR5 changes only to "one of `Operation` and `Command`". MP4 lists exactly G-0's callable tools |
| M11 | Gate design | Fixed: `McpLargeRequestGate` in the host, its own semaphore (2 in all, 1 per caller), after authorization, with a body data-rate deadline, never sharing the routes' slots and taken in a fixed order (MP37–MP39) |
| m1 | Open-item lookup filters are `partyId`/`partyOf` | Fixed in MP14 |
| m2 | Duplicate inbox upload answers 200 `duplicate: true` | Fixed in MP33 |
| m3 | The attachment route reads only the file; `UploadedContent` private; file name class | Fixed: no form; `UploadedContent` public and the `Response`; its `fileName` is visible (the caller's own cleaned name) and goes to `attachment.add` (MP34) |
| m7 | MP13 cited AR12; P-MCP history ordering | Fixed: MP13 cites AR11; P-MCP's MCP reads are MP16a |
| m9 | When `execute_plan` is listed | Fixed: exactly as `simulate` (decision 4) |
| m10 | Margin reason | Fixed: `+` escaped as `\u002B` by the .NET default encoder (about 8 %), `\/` about 1.6 %; the 16 MiB limit leaves 20 % |
| m12 | REST error order for a non-member bank upload | Fixed: stated in decision 5 (the command policy's refusal instead of the read refusal; both 403) |
| M14 | E-invoice proposals by agents | Approved by Villem on 5 Dec 2026 (*Villem's answers* 2), recorded in agent-redaction |
