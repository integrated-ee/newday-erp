# Slice 2 — identity: Entra sign-in, invitations, identity commands

**Goal.** People sign in with their Microsoft (Entra ID) account and get our own tokens, but only
after an admin invited them. Who belongs to a tenant and with which roles changes only through
`identity.*` commands, with history and audit, and the dev seed uses the same commands. Removing a
membership ends access on the next call. The web app signs in and out for real.

**Status.** Draft by the test author, 6 Nov 2026 (Slice 2 brief); revised 10 Nov 2026 for Villem's decision
to build it **local-first only**: no Azure or Entra resources are created or changed. Everything runs and is
tested on a laptop against a local fake Entra ID (section 7); registering the real Entra app is a later step
Villem approves. Villem reviews after the build. Ids I49 and up were added on 10 Nov; earlier ids keep their
numbers so the tests stay traceable.

**Issues.** #46 (Entra federation, just-in-time provisioning by invitation, offboarding, MFA proof),
#54 (remaining done-when: real sign-in and sign-out of the web app), #196 (identity commands replace
the dev seed's direct writes). Builds on ADR 0003 (identity in Slice 1).

Notation as in `docs/specs/slice-1.md`. **Given** state or committed commands · **When** a command
or a request · **Then** records saved, a typed error (`code`, field) or an HTTP outcome. Identity
commands are tenant-level (ADR 0003 item 6): they run with an empty company id and need a tenant-wide
role. Emails are compared normalized: trimmed and lower-cased (invariant culture).

## Model (public surface)

The identity module (`IdentityModule`, name `identity`, in `NewDay.Host`, namespace
`NewDay.Host.Identity`) is a module like any other: pure handlers, versioned records (ADR 0006,
master data). `NewDayHost.CreateBuilder` installs it whenever the caller's module list has none;
`Distribution.Modules()` lists it so the generated contracts show its commands.

| Record (category / key) | State | Saved by |
| --- | --- | --- |
| `identity.permission-set/{name}` | `PermissionSetState(Name, Commands)` | `identity.define-permission-set` |
| `identity.role/{name}` | `RoleState(Name, PermissionSets)` | `identity.define-role` |
| `identity.invitation/{invitationId}` | `InvitationState(InvitationId, Email, DisplayName, ExpiresOn, Roles, Status, LinkKeyHash, PersonId, Identity, AcceptedOn)`; status `Pending`, `Accepted`, `Cancelled` | invite, cancel, accept |
| `identity.membership/{personId}` | `MembershipState(PersonId, Email, DisplayName, Status, Identity, Roles, InvitationId)`; status `Active`, `Revoked` | accept, assign/remove role, revoke |

`RoleGrant(Role, Companies)`: `Companies` null means every company of the tenant. `LinkedIdentity(Issuer,
Subject)`: for Entra the token's `iss` (it contains the Entra tenant id) and `oid`; for dev users
`urn:newday:dev` and the sign-in name. A person is never keyed by email (design doc).

Commands: `identity.define-permission-set`, `identity.define-role`, `identity.invite-person`,
`identity.cancel-invitation`, `identity.accept-invitation`, `identity.assign-role`,
`identity.remove-role`, `identity.revoke-membership`. All map to the scope `identity.admin`
(ADR 0003 item 5, unchanged). `identity.accept-invitation` is issued only by the token service at
sign-in; REST and MCP refuse it (I29).

The token service and the authorizer keep reading the identity tables (`IdentityDbContext`), which
are now written only as the kernel commits identity commands (see Open questions, item 1).

Sign-in surface (`NewDay.Host.Identity`): `EntraOptions` (`ClientId`, `Authority`, `AllowedTenants`,
`Fake`), `FakeEntraOptions`, `FakeEntraTenant`, `FakeEntraUser`; paths `IdentityPaths.ExternalSignIn`,
`EntraCallback`, `Invitation`, `FakeEntra`; refusal codes `identity.not-invited`, `identity.unknown-tenant`,
`identity.provider-refused`, `identity.sign-in-failed` (`IdentityErrors`). The scopes are those of
`ScopeCatalog.Default` on `main`: `setup.admin`, `customer.write`, `sales.post`, `payment.post`,
`vendor.write`, `purchase.post`, `crm.write`, `identity.admin`.

## 1. Permission sets and roles

| # | Given | When | Then |
| --- | --- | --- | --- |
| I1 | — | `identity.define-permission-set` Bookkeeping [`customer.*`, `sales.*`] | Record `identity.permission-set/Bookkeeping` v1: name Bookkeeping, commands as given |
| I2 | — | Define a set with commands [`sales.*`, `Sales.*`] (or `sales.`, empty text) | Refused `identity.invalid-command-pattern` (field `commands[1]`); patterns as in `CommandPattern` |
| I3 | — | Define a set or a role named empty, blank, longer than 100 characters, or containing `/` | Refused `identity.invalid-name` (field `name`) |
| I4 | Set Bookkeeping | `identity.define-role` Accountant [Bookkeeping] | Record `identity.role/Accountant` v1. With [Bookkeeping, Nope]: refused `identity.unknown-permission-set` (field `permissionSets[1]`) |
| I5 | Role Accountant v1 | Define it again with the same sets; then with [Bookkeeping, Everything] | The first saves nothing (still v1); the second saves v2. Redefining a set works the same way |

## 2. Invitations

| # | Given | When | Then |
| --- | --- | --- | --- |
| I6 | Roles Admin, Accountant | `identity.invite-person` (invitation I, email `  Mari.Maasikas@Example.COM `, expires 2026-11-13, roles [Accountant for company C1], display name "Mari Maasikas") | Invitation I v1, `Pending`, email `mari.maasikas@example.com`, roles and expiry as given, no person yet |
| I7 | — | Invite `mari`, `a@b@c`, `mari maasikas@example.com`, `a/b@example.com` or an empty email | Refused `identity.invalid-email` (field `email`) |
| I8 | Roles Admin, Accountant | Invite with roles [Nope]; [Admin, Admin]; [Accountant for no companies (empty list)]; [Accountant for an empty company id] | Refused `identity.unknown-role` (field `roles[0].role`); `identity.duplicate-role` (`roles[1].role`); `identity.invalid-companies` (`roles[0].companies`) twice |
| I9 | Invitation I exists | Invite with an empty invitation id; with id I again | Refused `identity.invitation-id-required` (field `invitationId`); `identity.invitation-exists` (field `invitationId`) |
| I10 | Mari is an active member (email `mari.maasikas@example.com`) | Invite `MARI.MAASIKAS@example.com` | Refused `identity.already-member` (field `email`), suggesting `identity.assign-role` |
| I11 | Invitation I pending for Mari's email | Invite Mari again (invitation J) | J is `Pending`; I is saved `Cancelled` (v2). Accepting I afterwards is refused `identity.invitation-not-pending` |
| I12 | Invitation I pending | `identity.cancel-invitation` I | I `Cancelled`. Cancelling it again: `identity.invitation-not-pending`; an unknown id: `identity.invitation-not-found` (field `invitationId`) |

## 3. Accepting an invitation

The token service issues `identity.accept-invitation` when a person signs in (section 7). The handler
accepts when the invitation is pending, not expired on `acceptedOn`, and either the verified email
equals the invitation's or the link key hashes to the invitation's `linkKeyHash` (base64url without
padding of SHA-256 over the key's UTF-8 bytes). When several rules fail, the first of this order is
reported (more errors may follow it): `invitation-not-found`, `invitation-not-pending`,
`invitation-expired`, `invitation-mismatch`, `identity-linked`, `already-member`. For an invitation:
`invitation-id-required` or `invitation-exists`, then the email, the roles, `already-member`.

| # | Given | When | Then |
| --- | --- | --- | --- |
| I13 | Invitation I (I6) | `identity.accept-invitation` (I, person P, issuer `https://login.microsoftonline.com/{tid}/v2.0`, subject = oid, email `Mari.Maasikas@example.com` verified, accepted on 2026-11-10, display name "Mari M") | I `Accepted` with person P, the identity and the date; membership P v1 `Active`: email and display name from the invitation, the identity, roles [Accountant for C1], invitation I |
| I14 | Invitation I | Accept with the matching email not verified; or with another verified email | Refused `identity.invitation-mismatch` (field `email`) |
| I15 | Invitation I with the hash of link key `k1` | Accept with another, unverified email and link key `k1`; with link key `k2` | Accepted; refused `identity.invitation-mismatch` |
| I16 | Invitation I expires 2026-11-13 | Accept on 2026-11-14; on 2026-11-13 | Refused `identity.invitation-expired` (field `acceptedOn`); accepted |
| I17 | I accepted; K cancelled | Accept I again; accept K; accept an unknown id | `identity.invitation-not-pending` twice; `identity.invitation-not-found` |
| I18 | P is a member (active or revoked) with identity X; invitation L for another email | Accept L as person Q with identity X; accept L as P while active; accept a new invitation as P (revoked) with identity Y | Refused `identity.identity-linked` (field `subject`); `identity.already-member` (field `personId`); `identity.identity-linked`: a person keeps the identity they were linked with |
| I19 | P's membership revoked; P re-invited (invitation M, roles [Admin]) | Accept M as P with the same identity | Membership P `Active` again with roles [Admin] only (the old roles are not restored), invitation M |
| I20 | Invitation without a display name | Accept with display name "Mari M"; accept another with none | Membership display name "Mari M"; the email |
| I21 | — | Accept with an empty person id, issuer or subject | Refused `identity.person-id-required` (field `personId`); `identity.identity-required` (field `issuer` or `subject`) |

## 4. Roles of members and offboarding

| # | Given | When | Then |
| --- | --- | --- | --- |
| I22 | P active with [Accountant for C1] | `identity.assign-role` (P, Admin, every company); then (P, Accountant, [C1, C2]); then the same again | Roles [Accountant for C1, Admin]; then [Accountant for C1 and C2, Admin] (replaced in place); the third saves nothing |
| I23 | P active | Assign role Nope; assign to an unknown or revoked person; assign with companies [] | `identity.unknown-role` (field `role`); `identity.not-a-member` (field `personId`); `identity.invalid-companies` (field `companies`) |
| I24 | P active with [Accountant for C1, Admin] | `identity.remove-role` (P, Admin); then remove Admin again | Roles [Accountant for C1]; refused `identity.role-not-assigned` (field `role`) |
| I25 | P active | `identity.revoke-membership` P; then again | Membership `Revoked` (roles kept for history, they grant nothing); refused `identity.not-a-member` |
| I26 | accountant@dev signed in on the web app and through MCP; admin@dev signed in with `identity.admin` | Admin runs `identity.revoke-membership` accountant over REST | The accountant's next API call answers 403 `auth.no-membership`; their refresh is refused `invalid_grant`; a new sign-in to `dev` ends in `access_denied`; their MCP agent's calls answer 403. No restart, no cache |
| I27 | Same | Admin runs `identity.remove-role` (accountant, Accountant) | The accountant's `/api/identity/me` lists no companies; a refresh grants neither `customer.write` nor `sales.post` |
| I28 | Any identity record | `record.restore-version` on it (the kernel's generic restore) | Refused `identity.restore-not-allowed` (field `record`): identity changes go through identity commands |

Every scenario above runs simulate and execute (the `Scenario` DSL checks they agree and that a
simulation writes nothing). A retried command id returns the stored result.

**Property (model-based).** For random sequences of define, invite, cancel, accept, assign, remove and
revoke over a few emails, persons and roles, the module's records always equal a simple reference
model: at most one pending invitation per email; one membership per person, and no identity linked to
two persons; a membership is active exactly when its last accept is later than its last revoke;
replaying the kernel gives the same records.

## 5. Surfaces

| # | Given | When | Then |
| --- | --- | --- | --- |
| I29 | admin@dev with `identity.admin` | `POST /commands/identity.accept-invitation` (and `/simulate`); MCP `tools/list` | 403 `auth.internal-command` for both; the tool list has `identity_invite_person` and not `identity_accept_invitation` |
| I30 | admin@dev; accountant@dev (no `identity.admin`) | Each runs `identity.invite-person` over REST | Admin: committed, invitation pending. Accountant: 403 `auth.missing-scope` (rule `identity.admin`) |
| I31 | admin@dev, one pending invitation | `GET /queries/identity.people` with the demo company header; `GET /views` | Rows for admin@dev (active, Admin), accountant@dev (active, Accountant) and the invitee (invited, with the invited roles); fields `name`, `email`, `status` (`active`, `revoked`, `invited`) and `roles` (the role names, joined by ", "). `/views` has the grid view `identity.people`, so the web app lists People in its navigation |

## 6. Dev seed through commands (#196)

| # | Given | When | Then |
| --- | --- | --- | --- |
| I32 | Empty database, Development or Testing | Start | The seed runs identity commands as the system actor `seed`: permission sets Everything [`*`] and Bookkeeping [`customer.*`, `sales.*`, `vendor.*`, `purchase.*`, `contact.*`, `crm.*`, `payment.*`, `settlement.*`] (as on `main` since the purchases, CRM and payments streams), roles Admin and Accountant, and for admin@dev and accountant@dev an invitation and its acceptance with the dev identity (`urn:newday:dev`, the sign-in name) and the fixed person ids. Every Slice 1 sign-in still works |
| I33 | Seeded database | Restart | No new record versions: the seed's commands come back as duplicates |
| I49 | A seeded dev database where Bookkeeping now reads [`customer.*`, `sales.*`, `tax.*`] (as an earlier version seeded it and an admin changed it) | Restart | One `identity.define-permission-set` by `seed` saves a new version: the existing patterns in their order, then the seeded ones it lacks (`vendor.*`, `purchase.*`, `contact.*`, `crm.*`, `payment.*`, `settlement.*`). Seeded patterns are only added, never removed; `tax.*` stays (the merge rule `main` already applies to the tables). A second restart saves nothing |
| I34 | A database from Slice 1: the identity tables of the Slice 1 model with the dev users written directly, no identity records in the kernel | Start this version | It starts; admin@dev signs in with the same person id; one membership row per dev user; the membership records exist in the kernel |

Not through commands in this slice: the tenant row, OAuth client registrations, the service client's
principal and its role assignment, and agent principals created on consent (catalog and protocol data).

## 7. Entra ID as upstream provider (#46), local-first

Settings `Identity:Entra`: `ClientId` (Entra is on when set), `Authority` (default
`https://login.microsoftonline.com/organizations/v2.0`, multi-tenant), `AllowedTenants` (the Entra
directory ids whose users may sign in at all; required while Entra is on, no wildcard). The client secret
is the secret `identity-entra-client-secret`, or the certificate `identity-entra-client-certificate`
(base64 PKCS#12 with the private key; it wins over the secret and authenticates with `private_key_jwt`).
Locally they are user secrets. The callback is `/signin-entra`. Backchannel calls (discovery, keys, token)
go through the named HTTP client `newday-entra`. No test and no local run calls real Entra.

**The local fake Entra ID** (`Identity:Entra:Fake`, `FakeEntraOptions`): `Enabled`, and `Tenants`, each
with `Id` (the `tid`), `Name` and `Users` (`ObjectId` = `oid`, `Email`, `Name`, `EmailVerified` default
true, `Amr`, `Disabled`). The host serves it under `/_fake-entra`, multi-tenant like Entra:

- `/_fake-entra/{tid}/v2.0/.well-known/openid-configuration` per configured directory, issuer
  `{origin}/_fake-entra/{tid}/v2.0`; `/_fake-entra/organizations/v2.0/...` with the issuer template
  `{origin}/_fake-entra/{tenantid}/v2.0`, as Entra publishes it; 404 for an unknown directory.
- An authorization page listing the users (one form per user, hidden fields only, the button shows the
  email). Picking a user returns a code; a `Disabled` user gets `error=access_denied` (AADSTS50057), as
  Entra answers.
- A token endpoint (single-use code, PKCE S256, client secret) issuing RS256 ID tokens with Entra's claims:
  `iss` per directory, `tid`, `oid`, pairwise `sub`, `email`, `xms_edov` when verified, `amr`, `nonce`,
  `aud`, one-hour lifetime.

When the fake is on and `ClientId` is unset, the host points Entra at the fake with a per-start client
secret, serves the fake's backchannel in-process (no network call to itself, so it works on a TestServer),
and `AllowedTenants` defaults to the fake's directories. Allowed only in Development and Testing.
`appsettings.Development.json` turns it on with two directories (Contoso, Fabrikam) and a few users, so
`aspire run` shows "Sign in with Microsoft" next to the dev sign-in. Tests that need forged or broken tokens
use an in-process test fake behind `newday-entra` instead.

Every refusal below is an HTML page (HTTP 403) naming the code, with no sign-in session, no person, no
acceptance and no authorization code; the next authorize goes back to the sign-in page.

| # | Given | When | Then |
| --- | --- | --- | --- |
| I35 | Entra configured | Open the sign-in page | A link "Sign in with Microsoft". Without Entra there is no such link; with Entra and dev password sign-in (Staging) both are there |
| I36 | Admin invited `mari@contoso.test` (roles [Accountant for the demo company]) | Mari (Contoso directory) signs in to the web app with Entra: her token has `email` = that address and `xms_edov` = true (or `email_verified` = true) | Web app gets a code and a token for tenant `dev`; a new person (issuer = token `iss`, subject = `oid`) with an active membership and the invited roles; the invitation is `Accepted` with her identity |
| I37 | Mari signed in once | She signs in again | The same person id; no second person; no new record versions |
| I38 | No invitation for `nobody@contoso.test` | That Entra user signs in | 403 page naming `identity.not-invited` and the email |
| I39 | Invitation for Mari | Mari signs in with the email not verified (no `xms_edov`, no `email_verified`) | 403 page `identity.not-invited` |
| I40 | Invitation for Mari expired yesterday | Mari signs in | 403 page `identity.invitation-expired` |
| I41 | Invitation with a link key | Open `/account/invitation?tenant=dev&id={id}&key={key}`, sign in with Entra as a user with another email | 200 page naming the tenant; the person is a member; a following web sign-in gets a code without signing in again. The same link for another Entra user: 403 page `identity.invitation-not-pending`. A wrong key: 403 page `identity.invitation-mismatch` |
| I42 | Entra returns an ID token whose `iss` names another Entra tenant than its `tid` | Callback | Refused (the issuer is checked per tenant, as Microsoft requires for multi-tenant apps) |
| I43 | Entra configured with a client secret; or with a certificate | Sign in | The token request authenticates with the secret; or with a `private_key_jwt` client assertion signed by the certificate |
| I44 | `ClientId` set without secret or certificate; `ClientId` set without `AllowedTenants`; Production without Entra; the fake on in Staging or Production | Start | Refused at startup (`InvalidOperationException` naming the missing or refused setting: the two secret names; `Identity:Entra:AllowedTenants`; `Identity:Entra`; `Identity:Entra:Fake`) |
| I50 | `AllowedTenants` [Contoso, Fabrikam]; an invitation for `ann@northwind.test` | Ann from the Northwind directory signs in (a valid token); Bob from Northwind, not invited, signs in | Both: 403 page `identity.unknown-tenant`, never `identity.not-invited` (the page does not reveal whether an email is invited); Ann's invitation stays `Pending` |
| I51 | Invitation for Mari; her Entra account is disabled | She signs in: Entra sends the browser back with `error=access_denied` (AADSTS50057) | 403 page `identity.provider-refused`; no token request to Entra |
| I52 | Mari signed in once (member); then `identity.revoke-membership` | She signs in with Entra again | 403 page `auth.no-membership`; her membership saves no new version (a revoked member is not re-accepted) |
| I53 | Invitation for Mari | The ID token Entra returns is expired (beyond the 5-minute clock skew), not yet valid, for another audience, signed by a key Entra does not publish, without a `nonce`, with another sign-in's `nonce`, with a `tid` other than its issuer's, or with a `tid` that is not a directory id | 403 page `identity.sign-in-failed` (no detail of why); the invitation stays `Pending` |
| I54 | Invitation for Mari | The callback arrives in a browser that did not start the sign-in (login CSRF), with a changed `state`, or without `state`; Mari's own callback is sent a second time after it signed her in; Entra hands back an ID token already used for an earlier sign-in (a replayed token: its `nonce` is the earlier one) | 403 page `identity.sign-in-failed` each time. A forged or changed callback redeems no code at Entra (no token request), and the browser that did start the sign-in can still finish it; a replayed callback redeems nothing again |
| I55 | Mari (Contoso, oid X) is a member; tenant `other` exists, where a role names Mari's person but she has no membership | A Fabrikam user with the same `oid` X and the same verified email signs in; Mari signs in for tenant `other`; Ann is invited in `dev` and signs in for `other` before accepting | The Fabrikam user is another identity: 403 `identity.not-invited`, Mari's person is not used. For `other`: no code (`access_denied`), and her `dev` token gets nothing from `other`'s role. A sign-in for `other` does not accept Ann's `dev` invitation (it stays `Pending`) |
| I47 | Mari signed in with Entra | Her token-service sign-in session ends (the end-session endpoint of #235 deletes the session cookie; here the test deletes it) | The token service keeps no other cookie after the callback (no external-login, correlation or nonce cookie beyond what the dev sign-in also leaves), so the next authorize goes to the sign-in page. "Sign in with Microsoft" goes to Entra again with a new `state` and `nonce`, PKCE S256 and `prompt=select_account`, so on a shared computer the next person sees which account is used |
| I58 | The local fake on (Testing), directories Contoso and Fabrikam with users; Mari invited | Discovery per directory; Mari signs in on the web app through the fake's page; a disabled fake user signs in | Discovery: issuer `{origin}/_fake-entra/{tid}/v2.0` per directory, the `{tenantid}` template for `organizations`, 404 for an unknown directory. Mari: a code and a token for `dev`; her person's issuer is her directory's fake issuer, the subject her configured `oid`, `authenticationMethods` her configured `amr`. The disabled user: 403 page `identity.provider-refused` |

## 7a. Scopes of federated people and their agents

| # | Given | When | Then |
| --- | --- | --- | --- |
| I56 | Property: a random permission set (from `*`, module wildcards of every scope in `ScopeCatalog.Default` including `vendor.*`, `purchase.*`, `contact.*`, `crm.*`, `payment.*`, `settlement.*`, `identity.*`, and exact names), a role with it, granted for every company or for the demo company only; a person invited with that role | They sign in with Entra asking for a random subset of the catalog's scopes | The token carries a requested scope only if one of the role's patterns overlaps one of the scope's patterns (`CommandPattern.Overlaps`), and `identity.admin` only with a tenant-wide grant (identity commands are tenant-level). Every requested company-level scope the role overlaps is granted. Never a scope the role does not allow, whatever is asked |
| I57 | Mari signed in with Entra, Admin (tenant-wide) | She connects the MCP client (consent) asking for `identity.admin`; the agent invites someone over REST; then admin@dev removes Mari's Admin role | The agent's token: kind agent, on behalf of Mari's person, with `identity.admin`. Its invite commits with the agent as actor and Mari as `onBehalfOf` in the audit. After the removal the agent's next command is refused 403 `auth.not-permitted`: an agent never has more than its owner has now |
| I59 | The generated contracts | — | `ui-metadata.json` lists every public identity command (`identity.define-permission-set`, `identity.define-role`, `identity.invite-person`, `identity.cancel-invitation`, `identity.assign-role`, `identity.remove-role`, `identity.revoke-membership`) with `scopes` [`identity.admin`]; `identity.accept-invitation` is in neither the UI metadata nor the MCP tools |

## 8. MFA proof

| # | Given | When | Then |
| --- | --- | --- | --- |
| I45 | Mari's Entra token has `amr` [`pwd`, `mfa`] | She signs in, then runs a command over REST | `/api/identity/me` has `authenticationMethods` [`pwd`, `mfa`]; the audit records of her acceptance (actor: her person) and of her command carry them (`AuditRecord.AuthenticationMethods`, from `CommandContext.AuthenticationMethods`) |
| I46 | Dev sign-in without a password; Entra without `amr` | Sign in | `authenticationMethods` empty: nothing is claimed that the provider did not prove. Dev password sign-in records [`pwd`] |

Step-up for sensitive commands and our own passkey fallback are not in this slice.

## 9. Web sign-in (#54)

| # | Given | When | Then |
| --- | --- | --- | --- |
| I48 | The web app's default OIDC settings | — | It requests `identity.admin` too (the token service grants it only to roles that allow identity commands), so an admin sees the People commands in the palette, besides `setup.admin`, `customer.write`, `sales.post`, `vendor.write`, `purchase.post`, `payment.post`, `crm.write`; each scope once. **Superseded** by `docs/specs/ui-permissions.md` U86 to U89 (#346): the web app asks for exactly the scopes discovery advertises |
| I60 | The web app's sign-in (OIDC, not the mock) | Open `/signin`; the token service answers the web app's callback with `error=access_denied` (a person without access to the tenant); with another error | One "Sign in" button that starts the redirect with the page to return to, no dev user list. `access_denied`: the callback screen says the account has no access and to ask an administrator for an invitation (`auth.noAccess`, en and et), with a link back to sign-in; any other error: "Sign-in failed." as before |

`aspire run` already signs in for real (Slice 1, PR #209). The web app's sign-out and the token service's
end-session endpoint are #235; this stream covers only the federation side (I47). Registering the real
Entra app and setting `Identity:Entra` on dev Azure is a later step Villem approves.

## Not in this slice

- Entra tenant links and just-in-time provisioning without an invitation (design: membership with
  no roles plus an access request); group-to-role mapping; Google and AWS sign-in.
- Step-up within 15 minutes for sensitive commands; our own passkeys when the provider proves no MFA.
- Revoking a member's OpenIddict authorizations and tokens eagerly (I26 relies on the uncached
  checks of every call and refresh, ADR 0003 item 8); hourly re-check of the Entra account; SCIM.
- Membership end dates, accountant and auditor default durations, expiry warnings.
- Protection against removing the last admin (a handler cannot list members yet).
- Sending invitation emails; an invite form that makes the link key for the admin (the generated form
  sends no key, so invitations from the UI are accepted by verified email).
- Service clients, agent principals and tenants as commands.
- A Playwright test of the Entra flow through the local fake (it can come with #235's sign-out acceptance test).
- The end-session endpoint and the web app's sign-out (#235); signing out of Microsoft as well.
- Entra tenant links per tenant (by command); `AllowedTenants` is the deployment-wide allowlist until then.
- Re-checking the Entra account hourly (design: disabled upstream loses access within an hour).
- Any real Entra registration, Azure resource or Key Vault secret.

## Erratum, 22 Dec 2026: approvals and schedules with identity commands

I61: The history and versions of an approval or a schedule that carries `identity.*` or `person-data.*` commands in any version (in
its steps or follow-ups), and its record while it carries them, are read only by a person who may read those commands' own
history; anyone else gets the same 404 as for one that does not exist.

That there is such a request is no secret; what it contains is:

- **Lists and the approval card.** The queue, the schedule list and the approval card show that the request exists, and
  never its contents. The card is answered with 200 and withholds the input of each of these commands
  ([approval-review-card](../approval-review-card.md), RV5).
- **What a command answers with** follows the same rule, run or simulated, on REST and MCP. Whoever ran it sees every
  step and how it ended. Of a step with one of these commands, someone without the right sees the errors and warnings by
  code, field and rule, and the records and events by their kind, without their contents. A schedule that was saved with
  such a command is shown in the same way.
- **Approving** a request that carries one of these commands, as a step, as a follow-up or in a schedule it saves, needs the
  right to run that command at that moment, scope and role. Whoever made a waiting plan that approves the request needs it
  too ([policy-engine](../slice-4/policy-engine.md), decisions 13 and 16). Rejecting the request needs neither.
- **The asker's reason** is free text: the history of an approval gives it only when free text is asked for, for every
  approval ([ADR 0005](../../adr/0005-record-and-explain-ui.md), decision 2). In the activity log people see the reason of
  every command, by design ([provenance-and-activity-log](../provenance-and-activity-log.md), PV70 and PV71).

## Open questions (choices made)

1. **Where identity state lives.** The source of truth is the identity module's records in the
   kernel (history, audit, simulate, design rule 1). The token service and the authorizer keep
   reading the identity tables, and only the kernel's commit of an identity command writes them, in
   the same transaction (a projection of the records). Why: every check stays a cheap, uncached read
   (ADR 0003 item 8), and the Slice 1 tests that set up those tables directly as test setup keep
   working. The implementer picks the mechanism and records it in an ADR.
2. **Invite-only provisioning.** The design doc's tenant links with membership-without-roles are left
   for later; the brief asks for invitations only. An Entra user without an invitation gets
   `identity.not-invited`.
3. **Verified email.** Entra's `email` claim is not verified by itself. We count it as verified when
   the ID token has `xms_edov` = true (an optional claim the orchestrator adds to the app
   registration) or `email_verified` = true. Otherwise only the invite link works. The app registration
   must also emit the optional claim `auth_time` (bank spec, open question 22): step-up takes the sign-in time
   from it and from nothing else (no `iat` fallback), so without it every step-up command is refused (fail closed).
4. **Invite link.** The caller of `identity.invite-person` may send `linkKeyHash`; the key itself
   never reaches the kernel until it is used, and a used invitation cannot be used again, so the key in
   the acceptance's audit record is harmless. The link is
   `{issuer}account/invitation?tenant={slug}&id={invitationId}&key={key}`.
5. **Expiry without a clock.** Handlers have no clock, so `identity.invite-person` carries
   `expiresOn` (the UI and agents default it to 7 days ahead, the design's default) and the token
   service passes `acceptedOn` (today, UTC) to the acceptance.
6. **Re-inviting** an email with a pending invitation supersedes it instead of refusing, because a
   handler cannot tell whether the old one has expired.
7. **Contract names** follow the design doc and the reserved `identity.*` scope: the brief's
   `person.invite` is `identity.invite-person`, "remove membership" is the design's
   `identity.revoke-membership`.
8. **`identity.accept-invitation` is internal.** It is a module command (so it is simulated, audited
   and replayed like any other) but only the token service may issue it; the access policy refuses it
   on REST and MCP with `auth.internal-command`. Otherwise an admin could link any identity to any
   invitation.
9. **`amr` in the audit.** Carried as `CommandContext.AuthenticationMethods` and stored on every audit
   record, so an auditor sees whether a command came from a session with MFA. Our access and ID tokens
   carry the `amr` the provider proved; agents carry their owner's from consent.
10. **People list.** Any member with a role in the request's company may read the people of the
    tenant (names, emails, status, roles), as in most business software; changing them needs
    `identity.admin`.
11. **Identity schema upgrade.** The Slice 1 store creates its tables only when the schema is missing
    (ADR 0003 item 3). Whatever the implementation adds to the store must upgrade an existing Slice 1
    database (I34), as dev Azure has one.
12. **[Security] Unknown directories are refused before invitations are read.** `Identity:Entra:AllowedTenants`
    is a required, deployment-wide allowlist of Entra directory ids, with no `*` or `organizations` wildcard.
    Why: a multi-tenant app accepts tokens from any directory in the world; the allowlist keeps who can even
    reach the invitation check to directories Villem approved, and the page is the same whether or not the
    email is invited (no probing). Cost: inviting someone from a new directory means adding it to the
    setting until the design's per-tenant "Entra tenant links" (by command) arrive. Rejected for now: any
    directory may redeem an invitation.
13. **[Security] The local fake runs only in Development and Testing,** refused at startup elsewhere, with a
    per-start signing key and client secret, so nothing it issues is valid in another process. It is code in
    `NewDay.Host` (not a separate service), so `aspire run` needs no extra container.
14. **[Security] ID token checks.** Standard OpenID Connect relying-party checks (the ASP.NET Core OpenID
    Connect handler, MIT, is the expected tool): signature against the discovered keys, audience = our
    client id, lifetime with the default 5-minute skew, `nonce` and `state` bound to the browser by
    correlation cookies, PKCE S256 towards Entra, and the issuer checked per directory (`iss` must equal the
    authority's issuer template with the token's `tid`). Failures show one generic code,
    `identity.sign-in-failed`, so the page is no oracle; the reason goes to the log.
15. **[Security] Identity = issuer + `oid`.** Never `oid` alone (it is unique only within a directory) and
    never email. `sub` is not used: Entra's `sub` is pairwise per app and would change with a new app
    registration.
16. **[Security] Disabled accounts.** At sign-in Entra itself refuses a disabled account
    (`identity.provider-refused`); a revoked member is refused by us on every sign-in, call and refresh. An
    account disabled in Entra keeps a valid refresh token of ours until its membership is revoked: the
    design's hourly re-check is not in this slice (a known gap, listed under "Not in this slice").
17. **[Security] Sign-out.** Ending our session ends the federated sign-in too (no second cookie), but does
    not sign the person out of Microsoft: their Microsoft session belongs to their organisation. To keep a
    shared computer safe, every upstream sign-in asks Entra with `prompt=select_account`.
18. **Invitations per tenant.** A sign-in accepts only invitations of the tenant its authorization request is
    for (its `tenant` parameter, or the tenant the token service picks by default), so a sign-in for one
    tenant never makes the person a member of another.
19. **Internal commands are not in the generated contracts.** `identity.accept-invitation` is left out of the
    UI metadata and the MCP tools (I59) as well as being refused on REST and MCP (I29), so no client shows or
    offers it.
