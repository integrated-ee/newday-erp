# ADR 0014: Identity commands and Entra sign-in (local-first)

Status: accepted for Slice 2 (issues #46, #54, #196; spec `docs/specs/slice-2/identity.md`). Date: 2026-11-10.

Decisions made in code that the design doc and the identity spec leave to the implementer. The spec's open
questions 1–19 are followed as written; Villem's decision of 10 Nov holds: everything runs against the local fake
Entra ID, no Azure or Entra resource is created.

1. **Identity tables are a projection written in the kernel's commit transaction.** The kernel gets a generic
   seam, `PostgresKernelOptions.RecordSinks` (`IRecordCommitSink`): after the kernel's own writes and before
   `COMMIT`, each sink receives the records of its categories that the plan saved, with the connection and the
   transaction. The host's `IdentityRecordProjection` upserts `permission_sets`, `roles`, and for a membership
   its `persons` row, `memberships` row and `role_assignments`. A commit and its projection succeed or fail
   together, the token service and the authorizer keep their uncached reads (ADR 0003 item 8), and nothing else
   writes those rows for a person with a membership record. The sink sees only records, never commands, so the
   handlers stay pure. Kept outside the projection, as the spec says: the tenant row, OAuth clients, the service
   client's principal and role, and agent principals.
2. **Lookup records instead of listing.** Handlers cannot list records, so the module keeps two internal record
   categories: `identity.email/{tenant}:{email}` (the one pending invitation and the active member of an email)
   and `identity.linked-identity/{tenant}:{sha256(issuer, subject)}` (which person an identity belongs to). They
   are saved only alongside the invitation or membership they describe, and the generic restore is refused on
   every `identity.*` record.
3. **Invitations belong to a tenant through the lookup record.** The kernel holds one tenant per database, so an
   invitation record carries no tenant. Acceptance and cancellation require that the email's lookup record *in the
   command's tenant* points at the invitation; otherwise `identity.invitation-not-found`. So a sign-in for another
   tenant never accepts an invitation of this one (spec, open question 18).
4. **Internal commands.** `[InternalCommand]` (kernel abstractions) marks a command only the platform issues.
   `CommandContract.Internal` leaves it out of the UI metadata, the MCP tools and the OpenAPI document, and the
   host's access policy refuses it with `auth.internal-command` on REST and MCP. The command is otherwise a module
   command: simulated, audited, replayed.
5. **`amr` in the audit.** `CommandContext.AuthenticationMethods` is stored on every audit record (kernel schema
   version 3 adds `audit_record.authentication_methods`). It comes from the token's `amr` claims, which the token
   service copies from the sign-in session: the provider's `amr` for Entra, `pwd` for the dev password sign-in,
   nothing for the password-less dev sign-in.
6. **The OpenID Connect handler, plus what is ours.** Microsoft's ASP.NET Core handler (MIT) does state and nonce
   cookies, PKCE S256, the code exchange and the signature, audience and lifetime checks. On top: the issuer is
   validated per directory against the discovered `{tenantid}` template with the token's `tid`
   (`IssuerValidatorUsingConfiguration`); the nonce is carried in the protected state and compared with the ID
   token's in `OnTokenValidated`. That is the only nonce check: the token service handles the response there, so
   the handler's own protocol validation after the event never runs (a token without a nonce, or with another
   sign-in's, got through before this check existed). An unsigned ID token (`alg=none`) is refused (the handler
   accepts one from the token endpoint); a token with several audiences needs `azp` = our client id; a callback
   that carries `id_token` or `access_token` itself is refused in `MessageReceived` (code flow only); `AllowedTenants`
   is checked before any invitation; the token service signs its own session in from `OnTokenValidated` and handles
   the response there, so no external cookie is ever written. Every refusal is a 403 page naming one code; the
   reason goes to the log. A client certificate authenticates with a `private_key_jwt` assertion built in
   `OnAuthorizationCodeReceived`.
7. **Which tenant a sign-in is for.** The `tenant` parameter of the authorization request (or the invite link);
   else the one tenant the person has a membership row in; else the only tenant there is. A revoked member with
   no new invitation gets `auth.no-membership`; with a new pending invitation, the sign-in accepts it (I19).
8. **The local fake Entra ID** (`FakeEntraServer`) is code in `NewDay.Host`, mapped only when
   `Identity:Entra:Fake:Enabled` (refused at startup outside Development and Testing). Its signing key and client
   secret are made at every start. The token service's backchannel reaches it in-process through the named client
   `newday-entra`, at the origin of `Identity:Issuer` (default `http://localhost`), so the issuers in its tokens use
   that origin; the browser is sent to the fake's page at the origin it reached the token service on.
   `src/NewDay.Server/appsettings.Development.json` turns it on with two directories.
9. **The dev seed goes through commands.** With the PostgreSQL kernel the seed issues identity commands as the
   system actor `seed`, reading first, so a restart issues none (I33). A permission set's base is the table row
   when there is one (a Slice 1 database, or a row written before identity commands, is adopted), else the record;
   the seeded patterns it lacks are appended (I49). A substitute kernel in tests cannot project, so the seed then
   writes the tables directly as before.
10. **First-party clients in every environment.** The web app and MCP client registrations are made at every
    start, not only with the dev seed, so a production host that signs in only through Entra ID has them.
11. **Identity comes with its store.** `NewDayHost.CreateBuilder` adds the identity module only when a database is
    configured, like the token service; a host without one (contract tests) keeps exactly the modules it was given.
    `Distribution.Modules()` lists it, so the generated contracts show its commands.
12. **Scopes of tenant-level commands.** A token holds `identity.admin` only through a role granted for every
    company (`ScopeCatalog.IsTenantLevelPattern`), as identity commands are tenant-level (I56).
13. **Tenant isolation of identity records (security review M2).** Orchestrator's decision was to key every
    `identity.*` record by tenant. The committed tests address records as `IdentityStreams.Membership(personId)`,
    `IdentityStreams.Role(name)` and so on, without a tenant, so keying needs the test author's change first. Until
    then an ownership record, `identity.owner/{category}:{key}` (`RecordOwnerState`), names the tenant whose command
    made each permission set, role, invitation and membership. A command of another tenant treats such a record as
    missing (`identity.not-a-member`, `identity.invitation-not-found`, `identity.unknown-role`,
    `identity.unknown-permission-set`) and cannot reuse its name (`identity.name-taken`). Isolation covers reads as
    well: the people list leaves out records another tenant owns, and the history of such a record (and of another
    tenant's lookup records) answers not found (`IReadAccessPolicy.CheckHistoryAsync`). The orchestrator accepted
    this approach instead of tenant-prefixed keys (#194 item 52). Records from before this
    change have no owner and count as the current tenant's. The cost: one kernel database still holds one tenant's
    identity records, and a person who is a member of one tenant cannot accept an invitation of another in the same
    database (`identity.already-member`).
14. **The grant ceiling (security review, minor 7, orchestrator's decision).** Inviting with a role, or assigning
    one, needs the issuer's own active roles to cover every pattern of it (`CommandPattern.Covers`), for at least
    the same companies; otherwise `identity.grant-exceeds-own`. `identity.admin` alone does not let someone grant
    Admin. An agent is bounded by the person it acts for. Definitions are under the same ceiling, so a role given
    within it cannot be widened later: `identity.define-permission-set` refuses a pattern the issuer's own
    every-company roles do not cover (field `commands[i]`), and `identity.define-role` a set with such a pattern
    (`permissionSets[i]`). Nobody demotes or revokes someone who holds more: `identity.remove-role` and
    `identity.revoke-membership` need the issuer to cover all of the target's roles (orchestrator's decision in the
    re-review). The system actor (seed, setup) and callers whose id is
    not a principal id (test fixtures) have no ceiling; every principal of the token service has a GUID id.
15. **Web redirect URIs (security review M1).** The local ones (`http://localhost:5180`, Vite's `:5173`) are
    registered only in Development and Testing or where the dev tenant is seeded. Elsewhere only
    `Identity:WebRedirectUris`, each https or on a loopback host; anything else refuses to start. The web CORS
    origins follow the same list, and so do the post-logout URIs that #257 builds from it.
16. **Authority.** Outside Development and Testing it must be https. Its path must be `organizations/v2.0` or
    `common/v2.0`; a single-directory authority (a directory id or a domain name) refuses to start: its issuer is fixed, so the per-directory issuer check and `AllowedTenants` would not mean
    what they say.
17. **Logs and history.** `Microsoft.AspNetCore.Hosting.Diagnostics` logs warnings only, so request lines with
    invite link keys in their query are not written. The history of an `identity.*` record needs `identity.admin`
    (`IReadAccessPolicy.CheckHistory`); other callers get not found. Server-generated invite keys of 128 bits or
    more are a follow-up.
18. **Only one record sink.** An architecture test (`RecordSinkTests`) fails when anything but
    `IdentityRecordProjection` implements `IRecordCommitSink`. Rebuilding the identity tables from the records (as
    the kernel rebuilds its projections) is follow-up #265.
19. **Deploy order of kernel schema version 3.** The migration only adds a nullable column
    (`audit_record.authentication_methods`). Run it (`NewDay.Server migrate`, as the owner role) before starting
    this version: this version writes the column, and the previous one keeps working on the migrated schema.
20. **Sign-out hint.** `id_token_hint` lets the end-session endpoint (#257) sign out without asking only when the
    hint's subject is the person signed in to the token service; someone else's hint, or no session, gets the
    confirmation page.
