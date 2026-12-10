# ADR 0003: Identity and authorization for Slice 1

Status: accepted for Slice 1 (issues #46, #47). Date: 2026-11-05. Villem accepted the two departures
from the design (items 3 and 4) for Slice 1; follow-up issues track them.

Decisions made in code that the design doc (Platform tab) does not spell out, or where Slice 1 takes
a smaller step than the design.

1. **The token service runs inside the host.** OpenIddict 7 (Apache-2.0) lives in `NewDay.Host`
   (`NewDay.Host.Identity`), so `dotnet run`/`aspire run` needs no extra resource. Hosted environments
   set `Identity:Issuer=https://auth.newdayerp.com/`; the issuer must never change once tokens are
   issued. Locally the issuer is the server's own address. Moving it to its own Aspire resource later
   changes no client: they discover it from `/.well-known/openid-configuration` and
   `/.well-known/oauth-protected-resource`.
2. **Flows.** Web app: authorization code + PKCE (public client `newday-web`, first party, no consent).
   MCP clients: authorization code + PKCE + optional `resource` indicator (public native client
   `newday-mcp`; loopback redirects match any port, RFC 8252), explicit consent. Integrations: client
   credentials (`newday-dev-service`, secret only from user secrets). PKCE is required and `S256` is
   the only method. Access tokens live 10 minutes, codes 2 minutes, refresh tokens 30 days and rotate.
   Every access token has the audience `newday-api`; requested resources are accepted only for this
   server's own origin or `Identity:Resources`.
3. **Store.** OpenIddict's tables and ours (tenants, persons, memberships, permission sets, roles, role
   assignments, agent principals, clients) live in the schema `identity` of the Aspire database
   `newday`, through EF Core with Npgsql. The design puts persons, tenants and OAuth clients in a
   separate catalog database; Slice 1 has one database, so the split comes with multi-tenant hosting.
   Tables are created at startup when the schema is missing (under an advisory lock). **There are no
   identity migrations yet**: a model change needs a migration tool first.
4. **Identity data is written directly, not by commands.** The dev seed inserts rows. This departs from
   design rule 1 until `identity.*` commands (grant membership, assign role, revoke) exist (#47); the
   scope `identity.admin` and the tenant-level pattern `identity.*` are already reserved for them.
5. **Scopes map to commands by pattern.** `ScopeCatalog.Default` maps each scope
   (`<area>.<verb>`: `setup.admin`, `customer.write`, `sales.post`, `identity.admin`) to command
   patterns: an exact contract name, a module wildcard such as `sales.*`, or `*`. The most specific
   pattern wins, so every command has exactly one scope; a command no pattern covers is refused
   (`auth.unknown-command`), so a new module stays closed until it is mapped. The catalog is code, not
   an attribute on each command record; the contracts generator should read it for OpenAPI and MCP.
6. **Permission sets hold command patterns; roles bundle permission sets; role assignments name
   companies** (none = every company). A token gets the requested scopes the principal could use
   somewhere in the tenant. A command needs both: the scope in the token, and a role of the principal
   in the target company that allows it. Tenant-level commands (`company.create`, `identity.*`) need a
   tenant-wide role and run with an empty company id.
7. **Agent principals.** An agent client's token represents an agent principal, one per (tenant,
   client, owner), created on the owner's first consent with a ceiling of every command. Its effective
   permission is its ceiling intersected with the owner's current roles, checked on every command.
   `CommandContext.Actor` is the agent and `CommandContext.OnBehalfOf` the owner (new optional field in
   `NewDay.Kernel.Abstractions`, shared with the audit trail). A consent holds for one person in one tenant. Suggest-only mode, allowed-client lists and admin approval of unknown
   clients are not in Slice 1.
8. **Checks run on every call, uncached.** Membership, agent state and roles are read from the store
   on each command and on every token refresh, so revocation is immediate. The design's 60-second
   cache comes when load needs it.
9. **Development only, for now.** Signing and encryption keys are ephemeral (generated at startup,
   tokens die with the process). The password-less dev sign-in page is on only in Development and
   Testing and is refused in Production. Any other environment refuses to start until real keys and an
   upstream provider (Entra) are configured (#46).
10. **Refusals.** The REST filter answers 401 with a bearer challenge (including RFC 9728
    `resource_metadata`), 403 or 400, each with a `TypedError` body: `auth.unauthenticated`,
    `auth.missing-scope` (`rule` = the missing scope), `auth.not-permitted`, `auth.no-membership`,
    `auth.unknown-command`, `auth.company-required`. Refusals are logged (event 4601); writing them to
    the audit trail comes with the audit module (#33).
11. **Company ids are not checked against the tenant yet.** There is no company list in the identity
    store; a tenant-wide role passes for any company id, so isolation relies on the kernel keying every
    read and write by the token's tenant. The company setup work (#57) should give the authorizer a way
    to check that a company belongs to the tenant.
12. **Identity behind the contract surfaces.** With an identity store, identity replaces the
    development stand-ins of `ICallerContext` and `ICommandAccessPolicy` (ADR 0002, contract surfaces)
    and the REST and MCP endpoint group requires a bearer token, so `/mcp` answers 401 with
    `resource_metadata` for OAuth discovery; `/openapi/v1.json` stays public. The caller's company is the
    `X-Company-Id` header or, when the principal's roles name exactly one company, that company; an
    admin with every company must send the header. The policy is the same decision as `ICommandAccess`.
    Without a database identity installs nothing and the stand-ins apply (Development and Testing only).
    Known gap: the gateway builds one context per request, so a tenant-level command sent with a
    company header carries that company in its context.
