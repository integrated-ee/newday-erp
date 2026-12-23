# Platform — module hook for routes and workers; server-generated invite link keys

**Goal.** Two platform fixes from reviews. A module brings its own HTTP routes, services and background
workers through one hook, so `NewDay.Host` knows no business module and a module is added without editing
the host. An invite link's key is made by the server (256 bits from a CSPRNG), shown once to the admin who
asked for it, stored only as a hash, single use and expiring; a client can no longer choose a guessable key.

**Status.** Draft by the test author, 30 Nov 2026, from #263 and #264 and the orchestrator's brief. Agents
build from it; Villem reviews it afterwards and changes become follow-up issues.

**Issues.** #284 and #285 (section 3, 1 Dec 2026, from the #263/#264 review), #263 (from the #260 review: `NewDay.Host` references the documents module, and through it Sales,
Finance and Payments; its routes and render worker are wired in the host by hand), #264 (from the #261
review: the invite link key's entropy is the caller's choice and its unsalted hash is stored). Related
decisions on #194: 48 and 51 (identity security choices, keys kept out of logs), 56 (invoice PDFs and the
render worker), 52 (tenant isolation of identity records), 53 (grant ceiling).

Notation as in `docs/specs/slice-1.md`: **Given** state or committed commands · **When** a command, a
request or a build step · **Then** records, routes, services, an HTTP outcome or a typed error (`code`,
field, rule). Ids: `W` for the module hook, `Q` for invite link keys (`M` and `I` are taken by
`slice-1.md` and `slice-2/identity.md`; review-finding test names also use `M`). Invitation I, Mari, person
P, companies C1/C2, the dates Nov10/Nov13 and the roles Admin and Accountant are those of
`slice-2/identity.md`; `Hash(k)` is the invite link key hash defined there (base64url without padding of
SHA-256 over the UTF-8 bytes of `k`).

## 1. The module hook (#263)

### Model (public surface)

In `NewDay.Host` (namespace `NewDay.Host`):

- `IHostedModule : IModule` — a module's server edge:
  - `void AddServices(IServiceCollection services, HostedModuleContext context)`: the module's services,
    hosted workers (`services.AddHostedService<…>()`) and scheduled inputs (`IScheduledInput`).
  - `void MapRoutes(IEndpointRouteBuilder routes)`: the module's HTTP routes.
- `HostedModuleContext(IConfiguration Configuration, IHostEnvironment Environment, IReadOnlyList<IModule>
  Modules, bool HasDatabase)`: the host's configuration and environment, the installed modules (the caller's
  list plus the identity module the host adds) and whether `ConnectionStrings:newday` is set.
- `ModuleRouteMetadata(string Module)`: endpoint metadata naming the module that mapped a route.

Rules:

1. `NewDayHost.CreateBuilder(args, modules)` calls `AddServices` of every installed module that implements
   `IHostedModule`, exactly once each, in module order, **after** the host's own services (so `IKernel`, the
   blob store and the data source are already registered and a module may resolve them) and before the
   builder is returned (so the caller's own registrations come later and win, as the documents tests rely on).
2. `MapNewDay()` calls `MapRoutes` of every hosted module exactly once each, in module order, after the host's
   own routes. Each module's routes are mapped into a group that adds `ModuleRouteMetadata(module name)` to
   every endpoint and requires an authenticated caller: an anonymous request gets **401** (never a redirect to
   the sign-in page). A module opts a route out with `.AllowAnonymous()`. Without identity (no database, so no
   token service) module routes are anonymous, like the host's own routes.
3. Two routes with the same HTTP method and the same template, parameter names ignored (`/toy/{id}` equals
   `/toy/{key}`), are refused when `MapNewDay()` runs: `InvalidOperationException` naming the template and
   both owners (the module names, or `host` for one of the host's own routes). Different methods on one
   template are fine.
4. Only `MapNewDay()` maps module routes; `CreateBuilder` never does.
5. The documents module (`DocumentsModule`) implements `IHostedModule`: its content store, PDF renderer
   (`Gotenberg:Url`), system templates, the render worker (only when `HasDatabase`) and the routes
   `GET /documents/{type}/{number}`, `POST /documents/{type}/{number}/preview` and
   `GET /attachments/{id}/content` move out of the host into the module. Every approved documents test
   (`DocumentsHostTests`, spec `slice-2/documents.md`) keeps passing unchanged. The platform-level blob store
   (`Storage:*`, `IBlobStore`) and `NewDay.Host.Documents.DocumentsHosting.AttachmentDisposition` (used by an
   approved test) may stay in the host.
6. `NewDay.Host` references no `NewDay.Modules.*` (nor `NewDay.Localization.*`) project or assembly, and no
   source file under `src/NewDay.Host` names a `NewDay.Modules.` namespace. The same holds for every
   platform project: `NewDay.Kernel.Abstractions`, `NewDay.Kernel`, `NewDay.Kernel.Testing`,
   `NewDay.Contracts`, `NewDay.ServiceDefaults`. A module may reference `NewDay.Host` (the plugin direction).
7. The composition root (`NewDay.Server`) keeps naming the shipped modules (`Distribution.Modules()`) and
   keeps registering the exchange rate import input from its configured sources (spec currencies X57, open
   question 4).

### Scenarios

| # | Given | When | Then |
| --- | --- | --- | --- |
| W1 | The repository | Architecture check | `NewDay.Host.csproj` references no `NewDay.Modules.*` project, directly or transitively; the `NewDay.Host` assembly references no `NewDay.Modules.*` assembly; no `.cs` file under `src/NewDay.Host` contains `NewDay.Modules.` |
| W2 | The repository | Architecture check | The platform projects (`NewDay.Kernel.Abstractions`, `NewDay.Kernel`, `NewDay.Kernel.Testing`, `NewDay.Contracts`, `NewDay.ServiceDefaults`) reference no `NewDay.Modules.*` project, directly or transitively |
| W3 | A test module `toy.hello` (hosted) mapping `GET /toy/hello` (anonymous) that answers the configured `Toy:Greeting`; Testing, no database | Start the host with [finance, toy.hello] and `--Toy:Greeting=Tere`; `GET /toy/hello` | 200 `Tere`; the endpoint carries `ModuleRouteMetadata("toy.hello")`; the host's own routes (`/health`, `/commands/{name}`) carry none. No host code names the module |
| W4 | `toy.hello` also registers a hosted worker; a database (Docker) | Start the host | The worker ran once, resolving the host's `IKernel` from the same container |
| W5 | Hosted modules A and B, in that order, and a plain module; `ConnectionStrings:newday` set (the host registers `IKernel` and adds `identity` only with a database) | `CreateBuilder`, then `Build`, then `MapNewDay` | `AddServices` ran A then B, once each, during `CreateBuilder`, when `IKernel` was already registered; `MapRoutes` had not run yet; after `MapNewDay`, `MapRoutes` ran A then B, once each. The context: environment `Testing`, the configuration the host was given, the modules A, B, the plain one and `identity`; `HasDatabase` true. Without `ConnectionStrings:newday`: `HasDatabase` false, no `identity`, no `IKernel` |
| W6 | `toy.hello` maps `GET /toy/secret` without opting out; a database (Docker) | Anonymous `GET /toy/secret`; then with admin@dev's access token | 401, no `Location` header; then 200 |
| W7 | A maps `GET /toy/{id}` and B maps `GET /toy/{key}`; or A maps `GET /health`; or A maps `GET /toy/x` and B maps `POST /toy/x` | `MapNewDay` | Refused: `InvalidOperationException` naming `/toy/` and both `A` and `B`; refused naming `/health` and `host`; the last is served (both methods answer) |
| W8 | Modules finance, sales, documents, EU, EE; `ConnectionStrings:newday` set | Build the host and `MapNewDay` | `DocumentsModule` is an `IHostedModule`; `GET /documents/{}/{}`, `POST /documents/{}/{}/preview` and `GET /attachments/{}/content` exist, each with `ModuleRouteMetadata("documents")`; one hosted service is a type of the documents module's assembly (the render worker) |
| W9 | Modules finance and sales only (no documents) | Build the host and `MapNewDay` | None of the three documents routes; no hosted service from the documents assembly; no `ContentStore` service |
| W10 | The shipped server (`ServerApp.Build`, Testing, `ExchangeRates:UseFixed=true`) | Build | Every command whose module declares a scheduled input has one registered (`ScheduleWorker.MissingScheduledInputs` is empty, so `currency.import-rates` keeps its ECB input); the documents routes carry `ModuleRouteMetadata("documents")` |
| W11 | The approved documents host tests (D20, D33, D42, D42a, D43, D44, D27, B3, M2, Minor1) | Run unchanged | They pass: routes, storage, renderer and worker now come through the hook |

## 2. Server-generated invite link keys (#264)

### Model (public surface)

- **`[ServerFilled]`** (`NewDay.Kernel.ServerFilledAttribute`, on a command's positional parameter or
  property): a member only the server fills. It is left out of every generated contract (JSON Schema, OpenAPI,
  MCP tool input, UI metadata), and the command reader refuses a payload that names it:
  `contract.invalid-payload`, field = the member's JSON name, rule `server-filled`. The member must have a
  default; one without is a `ContractGenerationException` naming the command and the member.
- **`InvitePerson.LinkKeyHash`** is `[ServerFilled]`. Over REST and MCP an invitation is therefore accepted
  by verified email only, until an admin creates a link for it. Trusted server code (tests, seeds) may still
  set it; the handler then requires a well-formed hash (`identity.invalid-link-key-hash`, field
  `linkKeyHash`).
- **`InviteLinkKeys`** (`NewDay.Host.Identity`, in `src/NewDay.Host/Identity/InviteLinkKeys.cs`):
  - `KeyBytes = 32`, `KeyLength = 43`.
  - `NewKey()`: 32 bytes from `RandomNumberGenerator`, base64url without padding (43 characters, 256 bits).
  - `Hash(key)`: base64url without padding of SHA-256 over the key's UTF-8 bytes (the format of
    `slice-2/identity.md` section 3, unchanged).
  - `IsWellFormedKey(key)`, `IsWellFormedHash(hash)`: exactly 43 characters of `[A-Za-z0-9_-]`.
  - `Matches(hash, key)`: true only when both are given and `Hash(key)` equals `hash`, compared with
    `CryptographicOperations.FixedTimeEquals`. Every link-key comparison in the identity code goes through it.
- **`identity.issue-invitation-link`** — `IssueInvitationLink(CommandId, InvitationId, LinkKeyHash, IssuedOn)`,
  `[InternalCommand]`: sets the link key hash of a pending invitation, replacing any earlier one (the older
  link stops working). Refusals, first in this order: `identity.invitation-not-found` (field `invitationId`;
  also for another tenant's invitation), `identity.invitation-not-pending` (`invitationId`),
  `identity.invitation-expired` (`issuedOn`, when `IssuedOn` is after `ExpiresOn`), `identity.grant-exceeds-own`
  (`invitationId`, when the issuer does not hold every role of the invitation for its companies: a link lets
  any identity in), `identity.invalid-link-key-hash` (`linkKeyHash`). Saves the invitation's next version with
  only `LinkKeyHash` changed.
- **`POST /api/identity/invitations/{invitationId}/link`** (`IdentityPaths.InvitationLink`), body
  `InvitationLinkRequest(CommandId)`: needs `identity.admin` and a signed-in **person** (an agent's token is
  refused `identity.link-needs-person`, 403). The endpoint makes the key with `InviteLinkKeys.NewKey()`, issues
  `identity.issue-invitation-link` with `Hash(key)` and today (UTC) as the caller, and answers 200
  `InvitationLink(InvitationId, Link, ExpiresOn)` with `Cache-Control: no-store`, where `Link` is
  `{issuer}account/invitation?tenant={slug}&id={invitationId}&key={key}`. This answer is the only place the key
  ever appears: not in a record, an audit record, a log message or a later answer. A refusal of the command is
  422 with its typed error. A retry with the same `commandId` is 409 `identity.link-already-issued` with no link
  (the key cannot be shown again; ask again with a new `commandId`, which replaces the link).
- **The invite link page** (`/account/invitation`) refuses a key that is not well formed with the page
  `identity.invitation-mismatch` before any command runs, so a short key whose hash an older version stored
  can never be redeemed.

### Scenarios

| # | Given | When | Then |
| --- | --- | --- | --- |
| Q1 | — | `InviteLinkKeys.NewKey()`, many times | 43 characters of `[A-Za-z0-9_-]`, decoding to 32 bytes; 10,000 keys are pairwise distinct; over 4,000 keys every one of the 256 bit positions is set in 45–55 % of them |
| Q2 | — | `Hash`, `Matches`, `IsWellFormedKey`, `IsWellFormedHash` | `Hash("abc")` = `ungWv48Bz-pBQUDeXa4iI7ADYaOWF3qctBD_YfIAFa0`; `Matches(Hash(k), k)` true; false for another key, a key one character off, a null or empty key, a null hash, the hash given as the key. Well-formed: a new key, `Hash(anything)`; not: empty, `k1`, 42 or 44 characters, a `+`, `/` or `=` |
| Q3 | The source | Static check | `InviteLinkKeys.cs` uses `CryptographicOperations.FixedTimeEquals` and `RandomNumberGenerator`; no identity source compares a `LinkKeyHash` with `==`/`!=` (other than to `null`), `Equals` or `SequenceEqual`; nothing under `src/NewDay.Host` uses `System.Random` |
| Q4 | The shipped contracts | Generate; read an `identity.invite-person` payload with `linkKeyHash` | No `linkKeyHash` in its JSON Schema, MCP tool input, OpenAPI or UI metadata; the reader refuses `contract.invalid-payload`, field `linkKeyHash`, rule `server-filled`, and gives no command. Without it the payload reads, `LinkKeyHash` null |
| Q5 | A test command with an optional `[ServerFilled]` member; another with a required one | Generate; read | The optional one is in no generated contract and is refused when sent (rule `server-filled`); the required one: `ContractGenerationException` naming the command and the member |
| Q6 | The shipped contracts; admin@dev | Generate; `POST /commands/identity.issue-invitation-link` (and `/simulate`) | Not among the commands of the UI metadata and not in the MCP tools; only its label stands in `messages.commands` (explain-palette-et 7a, #1022); REST: 403 `auth.internal-command` both times |
| Q7 | Invitation I pending (I6) | `identity.issue-invitation-link` (I, `Hash(k1)`, Nov10) | I v2: the I6 state with `LinkKeyHash` = `Hash(k1)`; accepting with another, unverified email and `k1` is accepted (I15). Simulate equals commit |
| Q8 | I pending | Issue `Hash(k1)`, then `Hash(k2)` | I v3 with `Hash(k2)`; accepting with `k1` is refused `identity.invitation-mismatch`, with `k2` accepted |
| Q9 | I pending, expires Nov13; J accepted; K cancelled | Issue for an unknown id; for J; for K; for I on Nov14; on Nov13; with hash `""`, `k1`, a 44-character text, one with `+`; `identity.invite-person` (trusted) with hash `k1` | `invitation-not-found` (`invitationId`); `invitation-not-pending` twice; `invitation-expired` (`issuedOn`); saved; `invalid-link-key-hash` (`linkKeyHash`) each time; the same for the invite. Several failures: the first in the order above |
| Q10 | Mari (P) is Accountant for C1; an admin member; invitations with [Admin] and with [Accountant for C1] | Mari issues a link for each; the admin issues one for the first | Mari: `identity.grant-exceeds-own` (`invitationId`) for [Admin], saved for [Accountant for C1]; the admin: saved |
| Q11 | I pending in this tenant | Another tenant issues a link for I | `identity.invitation-not-found`; I unchanged |
| Q12 | I accepted through link `k` | Accept I again with `k` as another person; issue a new link for I | `identity.invitation-not-pending`, both: a link is single use |
| Q13 | I with link `k`, expires Nov13 | Accept with `k` on Nov14 | `identity.invitation-expired` (`acceptedOn`): a link expires with its invitation |
| Q14 | Property: random sequences of invite, issue link (a fresh key each time), cancel, accept with the latest key, an older key or a random one, and accept by verified email | Step by step against a model | A key is accepted only when it is the latest issued for a pending invitation not yet expired on that day; nothing is accepted twice; simulate and execute agree at every step |
| Q15 | admin@dev (`identity.admin`); fake Entra; Mari invited over REST without a key | `POST /api/identity/invitations/{I}/link`; then a Fabrikam user with another email opens the link; then another user opens it | 200 `{ invitationId, link, expiresOn }`, `Cache-Control: no-store`; the link is `/account/invitation` with `tenant=dev`, `id=I` and a well-formed key `K`; the record's `LinkKeyHash` = `Hash(K)`; the audit's actor is admin@dev's person. The first user becomes a member; the second gets 403 `identity.invitation-not-pending` |
| Q16 | Q15 after the link was issued, before it is used | Read every table of the database as text | `K` appears nowhere; `Hash(K)` is in the invitation record |
| Q17 | Q15 with every log message captured | Issue the link and walk it | No log message, at any level and category, contains `K` |
| Q18 | Mari invited | Link request without a token; accountant@dev (no `identity.admin`); admin@dev's MCP agent with `identity.admin`; admin@dev for an unknown invitation; admin@dev without `commandId` | 401; 403 `auth.missing-scope` (rule `identity.admin`); 403 `identity.link-needs-person`; 422 `identity.invitation-not-found`; 400 `contract.invalid-payload` (field `commandId`). No invitation version saved by any of them |
| Q19 | A link issued with command id X | The same request (X) again | 409 `identity.link-already-issued`, no `link` in the body; the invitation keeps its version; the first link still works |
| Q20 | Mari invited | Two link requests with different command ids at the same time | Each answer is 200 with its own key, or a typed refusal; afterwards the record's hash matches exactly one returned key, and only that key is accepted |
| Q21 | admin@dev | `POST /commands/identity.invite-person` (and `/simulate`) with `linkKeyHash` | 400 `contract.invalid-payload`, field `linkKeyHash`, rule `server-filled`; no invitation saved |
| Q22 | An invitation whose stored hash is `Hash("k1")` (a client-chosen key from before this change) | A user with another email opens the link with key `k1` | 403 page `identity.invitation-mismatch`; the invitation stays `Pending`; no person is created |

## 3. The link endpoint: the web app only, and in the generated OpenAPI (#284, #285)

From the review of #263/#264. Ids continue at Q23.

### Model (public surface)

- **Who may fetch a link.** Besides the rules of section 2 (`identity.admin`, a person, command access), the
  access token must have been issued by New Day's token service **to the web app**: its OAuth client id (the
  token's `client_id`, what `GET /api/identity/me` reports as `clientId`) is exactly `DevTenant.WebClientId`
  (`newday-web`, the first-party SPA; ordinal comparison). Any other client is refused **403
  `identity.link-needs-web-app`** (no field, rule `link-needs-web-app`), before a key is made or a command runs:
  no invitation version, no audit record, no `link` in the body. This holds for a person's token from the MCP
  client (were it registered as a person client) and from any other person client (`ClientKind.Web` with another
  client id). An agent's (or service's) token keeps its refusal `identity.link-needs-person`: that check comes
  first. The provider the person used to sign in (the dev sign-in, Entra, the local fake Entra) does not matter:
  the API only accepts New Day's own tokens, so Entra's `azp`/`appid` (New Day's app registration at Entra) never
  reach this check and must not be used for it.
- **`IdentityErrors.LinkNeedsWebApp`** = `identity.link-needs-web-app`, with `[Text]` and `[NextStep]` in en and et.
- **Endpoint contracts** (`NewDay.Kernel`, `src/NewDay.Kernel.Abstractions/EndpointContracts.cs`): an HTTP endpoint
  outside the generic surface is declared by its module as data, so the OpenAPI document is generated from its C#
  records like every other contract (design rule 5):
  - `EndpointContract(Method, Path, OperationId, Summary, Description, Request, Response, ResponseDescription,
    Parameters, Refusals)`: `Request`/`Response` are the C# record types of the JSON body and of the 200 answer
    (null for none); `Parameters` are the path parameters (`EndpointParameter(Name, Type, Description)`);
    `Refusals` the error answers (`EndpointRefusal(Status, Description)`, each with the `ErrorResponse` body).
  - `IModuleBuilder.Endpoint(EndpointContract)` registers one; `ModuleCatalog.Endpoints` lists them in
    registration order as `RegisteredEndpoint(Module, Contract)`. The declaration is metadata only: the route is
    still mapped by the host or the module's hook (`IHostedModule.MapRoutes`).
  - Catalog problems (`ModuleCatalogException`, naming the module and the culprit): a method other than `GET`,
    `POST`, `PUT`, `PATCH`, `DELETE`; a path not starting with `/`; a `{name}` in the path without a parameter,
    or a parameter not in the path; the same method and path, or the same operation id, twice (naming both modules).
  - The generator puts each under `paths[Path][method]` (lower case) with the operation id, summary, description,
    tag = the module name, its path parameters (required, schema from the parameter's type: a `Guid` is
    `{type: string, format: uuid}`), a required JSON request body `$ref` to the request record's schema, the 200
    answer `$ref` to the response record's schema, and each refusal with `ErrorResponse`. The record schemas go
    under `components/schemas` by the record's type name, made by the same schema generator as the wire records
    (camelCase, every member required, no additional properties, `uuid`/`date` formats); they are part of the
    contract fingerprint (`info.version`). Endpoint contracts are not MCP tools and not UI metadata.
- **The identity module declares the link endpoint**: `POST /api/identity/invitations/{invitationId}/link`,
  operation id `create_invitation_link`, tag `identity`, parameter `invitationId` (`Guid`), request
  `InvitationLinkRequest`, answer `InvitationLink`, refusals 400, 401, 403, 409, 422, 503. `contracts/openapi.json` is
  regenerated with it.

### Scenarios

| # | Given | When | Then |
| --- | --- | --- | --- |
| Q23 | Mari invited; a second person client `newday-test-desktop` (`ClientKind.Web`) registered; admin@dev signs in (dev sign-in) through it with `identity.admin` | Link request | `/me`: a person, client `newday-test-desktop`; 403 `identity.link-needs-web-app`, rule `link-needs-web-app`, no `link`; no invitation version, no audit record of the command id, `LinkKeyHash` null. admin@dev through the web app then gets 200 |
| Q24 | Mari invited; the MCP client's registration says person client (`ClientKind.Web`); admin@dev signs in through the MCP client (loopback redirect, MCP resource) | Link request | `/me`: a person, client `newday-mcp`; 403 `identity.link-needs-web-app`; nothing saved |
| Q25 | Fake Entra; Eva (Contoso) invited as Admin; Mari invited; the second person client of Q23 | Eva signs in with Entra on the web app and asks for a link; then signs in with Entra through the second client and asks again | 200 with a link whose key the record holds (the client id is New Day's `newday-web`, not the fake Entra app's); then 403 `identity.link-needs-web-app`, and the record still holds the first link's hash |
| Q26 | admin@dev's MCP agent with `identity.admin` (Q18) | Link request | Still 403 `identity.link-needs-person` (agents are refused as agents, not as the wrong client); covered by the approved Q18 test |
| Q27 | The shipped modules | Generate the contracts; read `contracts/openapi.json` | `paths["/api/identity/invitations/{invitationId}/link"]` has only `post`: operation id `create_invitation_link`, tag `identity`, path parameter `invitationId` (required, `uuid`), required body `$ref` `InvitationLinkRequest`, 200 `$ref` `InvitationLink`, 400/401/403/409/422/503 `ErrorResponse`, the 403 naming `identity.link-needs-person` and `identity.link-needs-web-app`. The checked-in file has the same |
| Q28 | The shipped modules | Generate | `InvitationLinkRequest`: exactly `commandId` (`uuid`), required, no additional properties. `InvitationLink`: exactly `invitationId` (`uuid`), `link` (string), `expiresOn` (`date`), all required, no additional properties. The property names are the records' members in camelCase |
| Q29 | A toy module declaring `POST /toy/greetings/{greetingId}/answer` with its own request and answer records | Generate | The path, operation, tag `toy.endpoint` and both schemas appear, made from the toy records (a nullable member has `null` in its type); `info.version` differs from the same catalog without the declaration |
| Q30 | Toy declarations: a `{name}` without a parameter; a parameter not in the path; two modules with the same method and path; two with the same operation id; method `FETCH`; path `toy/x` | `ModuleCatalog.Build` | `ModuleCatalogException` for each, naming the module and the path parameter, path, method or operation id (both modules for a duplicate) |
| Q31 | The shipped modules | Generate | No MCP tool and no UI metadata entry for `create_invitation_link`; `InvitationLinkRequest` is in neither |
| Q32 | The host with a database | Map the routes | Every endpoint the catalog declares (the link among them) is a mapped route with the same method and template |
| Q33 | `Identity:WebRedirectUris:0=http://localhost:5173/signin-callback` (a loopback http URI) | Start the host in Production; in Staging (no dev tenant); in Development | Production and Staging refuse to start, naming `Identity:WebRedirectUris` and the URI (the same with an https URI starts); Development starts, `newday-web` has the URI, and an authorization request through it gets a code. Testing keeps its loopback URIs (the tests use them) |
| Q34 | Q23's second person client, allowed refresh tokens; admin@dev with `offline_access` on it and on the web app | Refresh each token; ask for a link with each refreshed token | The other client's refreshed token: 403 `identity.link-needs-web-app`, nothing saved; the web app's refreshed token: 200. A refresh keeps the client id |
| Q35 | Mari invited; admin@dev on the web app | Link request with body `{commandId, "extra": 1}`; with `commandId` = the empty UUID; with a version-8 `commandId` | 400 `contract.invalid-payload`, field `extra`, rule `schema` (the body is read as the declared `InvitationLinkRequest`, no additional properties); 400 `contract.invalid-payload`, field `commandId`, rule `command-id-required`; 400 `kernel.reserved-id`, field `commandId`. No invitation version saved by any |
| Q36 | Mari invited | Link request without a token; admin@dev with `{invitationId}` = `not-a-uuid`; the shipped OpenAPI | 401 with `WWW-Authenticate: Bearer` and an `ErrorResponse` body `auth.unauthenticated`, as the command surface answers; 400 `contract.invalid-payload`, field `invitationId`. The declared 401 and 400 have `ErrorResponse` bodies, the 400 naming `invitationId`; a 503 is declared with `ErrorResponse`, naming `contract.kernel-unavailable` (rule `kernel-configured`) |
| Q37 | Toy declarations: `GET /records/{a}/{b}`; operation ids `toy_deposit` (the tool name of the toy module's `toy.deposit`), `toy_deposit_simulate`, `get_principal`; module A `GET /toy/{a}` and module B `GET /toy/{b}` | Generate the contracts; build the catalog | `ContractGenerationException` naming `/records/{a}/{b}` and the generic `/records/{entity}/{id}` (paths are compared with parameter names normalised); naming each operation id; `ModuleCatalogException` naming `/toy/{b}` (or `/toy/{a}`) and both modules |
| Q38 | A toy hosted module declaring `PUT /toy/contract-route` and mapping it with `MapContract`; the same declared as `PATCH`; the identity module | Start the host; call the route | `PUT` answers 200 and `POST` 405; declared `PATCH`, `PATCH` answers and `PUT` does not; the endpoint carries its `EndpointContract` as metadata. The invite link route carries the contract the identity module declares (equal to the catalog's) |

## Not in this increment

- A "Create invite link" action on the People screen and its Estonian texts; the endpoint is there for it.
- Sending invitation emails.
- Creating invite links through MCP (agents never see a link key; open question 9).
- Moving the exchange rate import input out of `ServerApp` into a hosted module (open question 4).
- Modules contributing their own scopes: the scope catalog (`ScopeCatalog.Default`) still lists module
  commands by name in the host. It is text, not a reference, but it is the next thing for a module to own.
- Hosted modules for partner (WebAssembly) code: partners contribute hooks inside commands, not routes or
  workers (design doc: integrations that need I/O are separate services).
- Per-module health checks, route prefixes and worker supervision beyond what ASP.NET Core gives.
- Salted or peppered link-key hashes (open question 6).
- Endpoint contracts for the other hand-mapped routes (the documents routes, `/api/identity/me`, the token
  service's own endpoints): the mechanism is there; moving them is a follow-up.
- The "Create invite link" screen; when it comes, it reads the answer's shape from the generated OpenAPI.
- Error texts per #272 (`[Text]`/`[NextStep]` in en and et) for the three new codes: added once #272 lands.

## Open questions (choices made)

1. **Where the hook lives.** In `NewDay.Host`, as `IHostedModule : IModule`, implemented by the module class
   itself. Why: approved tests build the host from `new DocumentsModule()` and expect its services, routes and
   worker, so discovery must come from the module list; a new product project would also change the approved
   architecture test's list of core assemblies. A module referencing the host is the plugin direction and
   makes no cycle once the host drops its documents reference. Rejected: an assembly attribute (hidden), a
   separate hosting object per module (a second list to keep in step with `Distribution.Modules()`), an
   HTTP-free route abstraction in the kernel (a second web framework to trust).
2. **Routes are authenticated by default**, tagged with their module, and duplicates refuse to start. Why: a
   module author who forgets authorization should get a 401, not an open endpoint; ASP.NET Core would only
   report a duplicate as an ambiguous match on the first request.
3. **Workers come through `AddServices`** (`AddHostedService`), not a separate worker hook: ASP.NET Core's
   hosted services already give start, stop and cancellation; the hook only decides who registers them.
4. **The exchange rate import input stays in `ServerApp`.** It is not in the host but in the composition
   root, which may name modules; its sources are a deployment choice (X57), and the approved X57 tests pin
   that a missing ECB URL fails in Testing too, which would stop every host test that installs the EU module if
   the module checked it itself. W10 guards that it stays registered. A hosted module can register scheduled
   inputs (W4 shows the mechanism); moving this one is a follow-up.
5. **Key size: 256 bits** (32 bytes, 43 base64url characters), above the issue's 128-bit floor at no cost.
6. **Hash: SHA-256, not salted or peppered** (a deviation from the issue's wording, for Villem's review).
   Salt and pepper protect low-entropy secrets against precomputed tables and offline guessing; a 256-bit
   random key cannot be guessed either way. A pepper would also put a secret into the pure handler or move the
   check out of it (no simulate, no audit). Keeping the format also keeps the approved I15/I41 tests valid.
   *Reverse:* store `salt$hash` with a per-invitation salt; the accept check and the I15/I41 tests change.
7. **The key is generated at the edge**, by the link endpoint, never in a handler (design rule 2); the kernel
   sees only the hash. The acceptance command still carries the key as before (`slice-2/identity.md` decision
   4): by then the link is used up, so its audit record holds a dead key.
8. **A separate internal command** instead of letting the endpoint fill `InvitePerson.LinkKeyHash`: an admin
   can make or replace a link for any pending invitation (also one made in the UI or by an agent), the audit
   names who created the link, and a lost link is replaced rather than re-invited.
9. **People only.** An agent's token cannot create links: a link is a bearer credential, and agents should not
   hold one (as with bank accounts, #215, and VAT treatment, #194 item 60).
10. **A retry shows no key.** The server keeps no key, so a retried request cannot show the same link again;
    409 says so and suggests asking again. Rejected: deriving the key from the command id and a server secret
    (retry-safe, but every key would fall with that one secret).
11. **`IssuedOn` comes from the endpoint's clock**, as `AcceptedOn` does at sign-in, so the handler can refuse a
    link for an expired invitation without a clock.
12. **The grant ceiling applies to links** (#194 item 53): a link lets any identity in, so an admin with fewer
    permissions could otherwise hand a broader invitation to an identity of their own.
13. **Older client-chosen hashes.** Records may still hold the hash of a short key a client chose. The link
    page refuses any key that is not 43 base64url characters, so those links stop working; the invitation can
    still be accepted by verified email, or an admin creates a new link. No data migration.
14. **`[ServerFilled]` is generic** (kernel abstractions), not an identity special case: the next server-made
    secret (e.g. a webhook signing key) uses the same rule, and the reader's refusal names it.
15. **A blank hash on `identity.invite-person` still means "no link".** Q9's "the same for the invite" covers
    `k1`, 42 or 44 characters and `+`/`=`, not the empty text: since slice 2 an invitation from trusted code with a
    blank `LinkKeyHash` is saved without a link, and nothing gains from refusing it. On
    `identity.issue-invitation-link` an empty hash is refused (`identity.invalid-link-key-hash`): that command
    exists only to set a link.
16. **"No log message" includes ASP.NET Core's own request logs (Q17).** `Microsoft.AspNetCore.Hosting.Diagnostics`
    logs every request's full URL, query string included ("Request starting ... ?tenant=…&id=…&key=…"), so the key
    of a walked link would reach any log sink, and an operator's log store is exactly where a bearer link must not
    sit. The host therefore redacts the `key` query value of `/account/invitation` (and of any URL it redirects
    through that carries it) before a log message is written, whatever level a sink asks for (Q17 enables Trace for
    its own provider, so a category filter alone does not pass it). How (a redacting logger decorator, a
    key-less redirect plus redaction of the first request, ...) is the implementer's choice.
    *Chosen (implementer):* the host wraps its `ILoggerFactory` (`LogRedaction`), so every logger masks the value of
    any `key` query parameter (plain, or URL-encoded inside another URL) in the message and in every structured value
    before any provider sees it. Masking every `key=` rather than only `/account/invitation` keeps the rule simple
    and costs nothing a log reader needs; the decorator adds one message formatting per enabled log call.
17. **The link endpoint authorizes like a command** (implementer). It asks `ICommandAccess` for
    `identity.issue-invitation-link`, so besides the `identity.admin` scope the caller needs an active membership and a
    role that allows the command, exactly as `POST /commands/...` would; then it refuses agents. Why: one access rule
    for every way a command runs.
18. **Duplicate routes** (implementer): the refusal of rule 3 applies when a module owns at least one of the two
    routes; two host routes are the host's business and are not policed here. A route without a method list (any
    method) collides with every method on its template. The check runs when `MapNewDay()` returns, so it sees only the
   routes mapped by then; a route the caller maps afterwards is not checked.
19. **An empty `key` on the link page** stays `identity.invitation-not-found` (404) as in slice 2; any other key that is
    not 43 base64url characters is `identity.invitation-mismatch` (403), per Q22.
20. **`InviteLinkKeys.Matches` accepts any key whose hash matches** (implementer, after review). The reviewer suggested
    refusing a key that is not well formed in `Matches` as a second line of defence for Q22. Not done: `Matches` is the
    acceptance handler's comparison, and the approved slice-2 test I15 accepts the short key `k1` in the kernel (a key
    a client chose under slice 2). The link page refuses malformed keys before any command runs (Q22), which is the
    only way a key arrives from outside. *Reverse:* add the check to `Matches` and change I15 to a well-formed key.
21. **The redacting logger factory is checked at start-up** (implementer, after review): `MapNewDay()` stops when the
    resolved `ILoggerFactory` is not the host's, so a later replacement (another logging library, a module's
    `AddServices`) cannot drop the redaction silently. Exceptions are redacted too: one whose text carries a key is
    logged as a copy with the key masked in its message and `ToString()` (Kestrel's bad-request exception names the
    request target).
22. **"The web app" is the client id `newday-web`, not `ClientKind.Web`** (#284). The kind says a client gets person
    tokens; it does not say the client is ours. Another person client (a desktop app, a misregistered MCP client)
    could otherwise fetch a bearer link. The id is the constant the token service registers the SPA under; when the
    web app's client id becomes configurable, this check reads the same setting. A stolen web-app token still
    passes, as for every other web-app call; the short token life and `no-store` are the defence there.
23. **A new code, not `identity.link-needs-person`** (#284): the caller is a person, so "needs a person" would
    mislead; `identity.link-needs-web-app` says what to do (use the web app). Agents keep the old code (Q26), so
    the approved Q18 test stays valid.
24. **New Day's token, not Entra's** (#284): the issue asks about Entra's `azp`/`appid`. The API never accepts an
    Entra token: Entra (and the local fake) only signs the person in to New Day's token service, which issues the
    access token to the client. So the check reads New Day's `client_id` claim, the same with every sign-in provider
    (Q23 dev sign-in, Q25 fake Entra). Checking Entra's `azp` would refuse every Entra user (their `azp` is New
    Day's app registration at Entra, never `newday-web`) and would not apply to dev users at all.
25. **A generic endpoint contract, declared through `IModuleBuilder`** (#285), instead of a hand-written entry in
    `OpenApiDocument`. Why: the generator lives in `NewDay.Contracts`, which cannot see `NewDay.Host`; the module
    catalog is how every other contract reaches it, and the drift test stays as it is. The declaration is data in
    `NewDay.Kernel.Abstractions` (method, path, record types), not a route abstraction (open question 1 rejected
    that): routes stay ASP.NET Core's, and Q32 checks the two agree. Rejected: an attribute on the records (no
    place for the path and refusals), a second list in the host (drifts).
26. **The web app needs no change now** (#285): no screen calls the link endpoint yet (the People-screen action is
    not in this increment) and `web/` holds no hand-written type for it. The rule for that screen: read the answer's
    shape from `contracts/openapi.json`; never hand-write it.
27. **Catalog and generator checks beyond Q30** (#285, implementer). The method must be one of the five in upper case
    (`post` is refused, so the OpenAPI key and the route agree); paths are compared ignoring case for a duplicate
    (ASP.NET Core routes do); a refusal status outside 400–599 or given twice is a catalog problem (it would overwrite
    an answer in the OpenAPI). The generator refuses a declared path of the generic surface (`/commands/...`,
    `/simulate`, `/plans`, explain, history, reads, `/contracts`, the OpenAPI document) and a request or answer record
    whose type name is a wire record's or another endpoint record's (both go under `components/schemas` by name). The
    endpoints enter the fingerprint only when a module declares one, so a catalog without any keeps its version.
28. **The web app's client id only means something if its redirect URIs are ours** (review of #284, Q33). A local process
    can run the code flow as `newday-web` through a loopback redirect and so pass the client-id check. Outside
    Development and Testing a configured http loopback URI for the web app therefore refuses to start (as an http URI
    off loopback already does, M1); https URIs stay allowed. *Not changed:* in Staging with the dev tenant seeded (the
    Azure dev environment) the local default URIs stay registered, because the approved `DevPasswordSignInTests` and
    I46 sign in through them; that environment has well-known dev users anyway. Removing them needs those tests changed
    (follow-up, for the orchestrator).
29. **The link body is read like a command** (Q35): unknown members are `contract.invalid-payload` with rule `schema` and
    the member as field, the same answer `POST /commands/...` gives; the empty and the version-8 command ids keep their
    refusals.
30. **Declared answers are tested against the endpoint** (Q36). The 401 answers like the command surface (an
    `ErrorResponse` with `auth.unauthenticated` and a Bearer challenge), so one client error handler serves both; a
    malformed `{invitationId}` is a typed 400 rather than a 404 from a route constraint. The 503 for a server without
    kernel or identity store is declared; it cannot be reached through a started host (identity needs the database),
    so only its declaration is tested.
31. **Collisions are found where the information is** (Q37): the catalog compares declared endpoints with each other
    (parameter names normalised: `/toy/{a}` and `/toy/{b}` are one route); the generator, which alone knows the generic
    surface and the command tool names, refuses a declared path or operation id that clashes with them
    (`ContractGenerationException`).
32. **Routes are mapped from their contracts** (Q38): `EndpointContractRoutes.MapContract(contract, handler)` reads the
    method and path from the declaration and attaches the contract as endpoint metadata; the link endpoint uses it, so
    a changed declaration moves the route with the OpenAPI.
33. **How the review follow-up is built** (Q33–Q38, implementer). The link handler authenticates the bearer token
    itself (no `RequireAuthorization` on the route), so the 401 carries the `ErrorResponse` body and the challenge as
    `RequireCommand` gives them; `{invitationId}` is bound as a string and parsed, so a malformed id is the typed 400 (rule
    `uuid`). The body is read by `CommandReader.ReadBody<T>` (the command reader's member and required rules) and the
    command id by `CommandReader.CommandIdError` (the command surface's empty and version 8 refusals). The generator
    checks declared endpoints against the generic OpenAPI document it builds without them (its paths, normalised, and
    operation ids) and every command's tool name, internal ones included, instead of a hand-kept list. `MapContract`
    also names the route by the operation id.
