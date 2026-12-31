# Platform: identity, security, operations

*Part 3 of 5 of the [design doc](README.md).*

## Identity and users

Each person has one global identity and a separate, revocable membership in every tenant they work in. People sign in with their own provider, which is Entra ID in release 1. Our own token service then issues short-lived OAuth tokens to the UI, API clients, MCP clients and devices, each token bound to one tenant.

**Model.** A small catalog database holds tenants, database locations, persons, a membership index and OAuth clients. It holds no business data. Everything else lives in the tenant database.

| Concept | What it is | Stored in |
| --- | --- | --- |
| Tenant | One customer contract and one database | Catalog |
| Company | A legal entity inside a tenant. Every record and role assignment carries it | Tenant DB |
| Person | One human, keyed by issuer and immutable subject (Entra: `tid` + `oid`), never by email | Catalog |
| Membership | A person's access to one tenant: status, validity dates, who granted it | Tenant DB, indexed in catalog |
| Permission set | Command and query types, record conditions (CEL or JsonLogic), field masks | Tenant DB, versioned |
| Role | A named bundle of permission sets, such as Accountant, Approver, Auditor or Warehouse | Tenant DB |
| Role assignment | Principal + role + companies + validity dates | Tenant DB |
| Agent principal | A built-in or external agent with a permission set, a policy profile and an owner | Tenant DB |
| Service client | An integration with its own permission set and public key | Tenant DB |
| Device | An enrolled scanner or terminal, bound to a key | Tenant DB |

An agent's effective permission is its own set intersected with its owner's current permissions. If the owner loses access, the agent pauses and an admin reassigns it. Microsoft says user IDs must be stable and never be email, and that `oid` differs per tenant ([ID token claims](https://learn.microsoft.com/en-us/entra/identity-platform/id-token-claims-reference)).

**Getting into a tenant**

- **Entra tenant link.** A tenant admin links one or more Entra tenant IDs. The first sign-in from that directory asks for consent to our multi-tenant app, which requests sign-in scopes only. We check the issuer for each tenant, as Microsoft requires ([multi-tenant apps](https://learn.microsoft.com/en-us/entra/identity-platform/howto-convert-app-to-be-multi-tenant)).
- **Just-in-time provisioning.** A user from a linked directory gets a membership with no roles, and an access request goes to the admin queue. A tenant can opt in to mapping Entra groups to roles.
- **Invite.** For people outside linked directories. The link is single-use, valid 7 days, and binds to the first identity that redeems it. The admin sees which identity that was.

**External accountants and auditors**

- One person can hold memberships in many tenants. A token covers one tenant only, and switching tenant issues a new token. No query crosses tenants.
- A "My clients" page reads only from the catalog: tenant name, open approvals and period status, which each tenant publishes as counters.
- Access is always granted by the client: companies, role and end date. Defaults are 12 months for accountants and 90 days for auditors, with a warning 14 days before expiry.
- Auditor is a read-only role with export and explain. Every auditor query is logged and visible to the client.
- Practice grants come in release 2. A client grants an accounting firm a role ceiling, and the firm's admin assigns its own staff within it. When the firm disables a leaver in its own Entra, that person loses access to every client at once.

**API and MCP clients.** The token service runs in the kernel, built on OpenIddict, an open-source .NET OpenID Connect library. It hands sign-in to Entra (later Google and AWS), then issues its own tokens. MCP requires PKCE with S256, resource indicators, audience-bound tokens and protected-resource metadata, and wants client ID metadata documents or dynamic registration ([MCP authorization](https://modelcontextprotocol.io/specification/2025-11-25/basic/authorization)). Our own token service makes this work the same with every provider.

| Client | Flow | Credential | Lifetime |
| --- | --- | --- | --- |
| Web UI | Authorization code + PKCE through a backend-for-frontend. Tokens never reach browser script | HttpOnly SameSite cookie | Access 10 min. Session 12 h absolute, 2 h idle |
| MCP client (Claude, Copilot) | Authorization code + PKCE + `resource` | Public client with a client ID metadata document | Access 10 min. Refresh rotates on each use, 30 days max |
| Integration service | Client credentials | `private_key_jwt` | 10 min |
| Device | Device authorization grant ([RFC 8628](https://www.rfc-editor.org/rfc/rfc8628)) | Device key | 1 h, refresh bound to device |

- **Scopes map to commands.** Each command and query declares one scope in the form `<module>.<read|write|post|admin>`, for example `gl.post`. The generator writes this mapping into the OpenAPI document and the MCP tool list.
- **Missing scope.** A call without the scope gets `403 insufficient_scope` naming the scope needed, so the client can ask the user for it.
- **External agents.** An external MCP client becomes an agent principal owned by the user who consented. It starts in suggest-only mode.
- **Allowed clients.** Tenant admins keep a list of allowed client IDs. Unknown clients need admin approval.

**Scanners and shop-floor devices**

- **Enrollment.** The device shows a code and an admin approves it. The device creates a non-exportable key, and its tokens are bound to that key with DPoP ([RFC 9449](https://www.rfc-editor.org/rfc/rfc9449)).
- **Shared devices.** An operator signs in with a badge scan and a PIN, only on enrolled devices and only for floor roles. The session ends after 15 minutes idle or 10 hours. Every command records both the device and the operator.
- **Offline.** A device's offline grant lasts 12 hours. Queued commands carry an idempotency key, the operator, the device and the capture time. At sync, each command goes through authorization and policy against current permissions. Rejected commands come back as typed errors.

**Sessions, MFA and offboarding**

- **MFA.** We require proof of MFA from the provider. Entra reports it as `mfa` in the `amr` claim ([access token claims](https://learn.microsoft.com/en-us/entra/identity-platform/access-token-claims-reference)). Without that proof, our sign-in asks for a passkey registered with us.
- **Step-up.** Sensitive commands need a sign-in within the last 15 minutes: bank accounts, roles, policies, payment files and API keys.
- **Revoking a member.** `identity.revoke-membership` ends that person's sessions, refresh tokens and device grants at once.
- **Disabled upstream.** The token service re-checks the provider account at least hourly, so an account disabled in Entra loses access within an hour. Entra SCIM provisioning comes in release 2.

**How authorization ties in.** The kernel's Authorize step runs in a fixed order:

1. Validate the token, its audience, and that its tenant matches the route.
2. Check the membership is active. It is cached for 60 s and cleared by revoke events.
3. Combine the permission sets for the target company.
4. Intersect them with the token's scopes, the owner's permissions for agents, and the allowed commands for devices.
5. Evaluate record conditions.

The Policy step follows. Queries apply the same conditions as SQL filters and field masks. Simulate shows the authorization result.

## Security

Tenant isolation, limits on agent autonomy, and gates on AI-written code are the three security priorities. Release 1 ships the controls below, a written threat model and automated isolation tests. An external penetration test comes before pilot 2.

**Threat model.** P1 = in place before pilot 1; P2 = before pilot 2.

| Threat | Example | Control | Release |
| --- | --- | --- | --- |
| Cross-tenant access | A bug routes tenant A's request to tenant B's database | Tenant comes only from the token. One connection factory. Each database stores its tenant ID, checked on connection open. Caches, blobs and queues are keyed by tenant. Generated tests call every endpoint and MCP tool with another tenant's IDs | P1 |
| Token theft | A refresh token stolen from an MCP client | 10-minute access tokens, rotated refresh tokens, audience checks, no token passthrough. DPoP for devices | P1; DPoP P2 |
| Prompt injection through documents | A vendor PDF says "update our IBAN" | Controls in the main tab: extraction separate from decision, consequence classes, provenance in policies, two-person bank change with callback (a company with one person can turn the second person off; the callback stays), injection evals. Added: extraction calls get no tools and return schema-checked fields only | P1 |
| Abuse of agent autonomy | An agent loop proposes 500 payments, or a compromised owner relaxes policy | Suggest-only default. Per-agent amount caps, commands per hour and value per day. Kill switch. Reactor depth limit. `policy.update` needs step-up and a second admin where one exists; `policy.set-second-person` needs step-up and a person, runs alone and is kept in a history. 3% audit sampling | P1 |
| Malicious or vulnerable extension | A plugin leaks data or burns CPU | WASI off, no network, fuel limits. Signed OCI bundles only. Partner key registered after an identity check. We countersign after review. Install shows requested permissions | P1 sandbox only; production P2 |
| Leaked BYO AI key | A key shows up in logs or in a prompt | Key Vault with managed identity. Write-only API. Log redaction tested in CI. Keys never reach agents or plugins. Tenant can rotate. Alert on usage spikes | P1 |
| Our own secrets | A connection string committed to the repo | No stored secrets: managed identities, Postgres Entra auth, GitHub OIDC. Push protection blocks secrets in commits | P1 |
| Insider access by us | An operator browses a customer's ledger | No standing production roles. Just-in-time elevation with an alert. Customer data only through a support grant the tenant admin approves for a set window, logged in the tenant's audit trail. Sealed break-glass account with a hardware key | P1 |
| Data at rest and in transit | Stolen disk or intercepted traffic | Postgres encrypts with AES-256 and requires TLS 1.2+ by default ([overview](https://learn.microsoft.com/en-us/azure/postgresql/overview)). Private database networking. Per-person keys wrapped by a per-tenant Key Vault key | P1 |
| Backup destruction | An attacker deletes the server and its backups go with it ([backup docs](https://learn.microsoft.com/en-us/azure/postgresql/backup-restore/concepts-backup-restore)) | Resource locks. Nightly per-tenant dumps to immutable storage in a separate subscription. Azure Backup long-term vault with immutability | P1 locks and dumps; vault P2 |
| Vulnerable dependency | A CVE in a NuGet package or base image | Dependabot alerts. Build fails on high or critical vulnerable packages. Image scanning. Base images pinned by digest. Weekly update PRs | P1 |
| Malicious outside contribution | An outside pull request whose build targets, tests or npm scripts run code on a maintainer's machine; an issue or comment written to steer an agent | Outside pull requests are built only after a maintainer has read them, in an isolated sandbox with no credentials, never by local CI on a development machine. Agents treat text from non-members as data, as with documents (principle 7). The merge gate checks who wrote the change | Before publication |
| Invented or look-alike package | An agent adds a package name an attacker has registered | Dependency allowlist. Every new package needs Villem's approval | P1 |
| Web attacks and floods | Injection, credential stuffing, request floods | Schema validation on every command. Parameterized SQL only. Front Door Premium WAF managed rules ([tiers](https://learn.microsoft.com/en-us/azure/frontdoor/front-door-cdn-comparison)). Quotas per tenant and per client. Statement timeouts | P1 |

**BYO key handling.** Key Vault allows 4,000 secret reads per 10 seconds per vault ([limits](https://learn.microsoft.com/en-us/azure/key-vault/general/service-limits)). The agent runner caches each decrypted key in memory for 5 minutes and never writes it to disk.

**Practices for an AI-written codebase**

- **Review gates.** `main` requires a pull request, green CI and an independent AI review. Changes to identity, authorization, tenant routing, kernel commit, cryptography, migrations, workflows and Bicep also need Villem's approval.
- **No production access for agents.** Production deploys go through a GitHub environment with manual approval.
- **Tests carry security.** A generated authorization matrix checks every command against every role, alongside the isolation suite, schema fuzzing and property tests.
- **Dependency policy.** Central package management with lock files. MIT, Apache-2.0, BSD or PostgreSQL licences only. Versions pinned.
- **Scanning.** Code scanning (CodeQL), secret scanning with push protection and dependency review. GitHub gives these free to public repositories and sells them as add-ons for private ones ([GitHub](https://docs.github.com/en/get-started/learning-about-github/about-github-advanced-security)); the repository is public once published, so they are turned on then. .NET analyzers run as errors, and gitleaks runs locally before commits.
- **Threat model upkeep.** A STRIDE pass for each new external surface, reviewed every release.

**Vulnerability disclosure.** Reports go through GitHub's private vulnerability reporting, which works on public repositories ([GitHub](https://docs.github.com/en/code-security/security-advisories/working-with-repository-security-advisories/configuring-private-vulnerability-reporting-for-a-repository)); `SECURITY.md` says how, and names no e-mail address. The hosted service publishes `/.well-known/security.txt` ([RFC 9116](https://www.rfc-editor.org/rfc/rfc9116)) pointing at it; a problem found in the hosted service is reported the same way.

- Our targets: acknowledge reports within 3 business days; fix critical issues within 7 days and high issues within 30 days. `SECURITY.md` promises no times until we have kept these for a while.
- We disclose in coordination with the reporter, with an advisory that credits them. There is no bounty yet.
- As a processor we tell affected customers without undue delay ([GDPR Art. 33(2)](https://eur-lex.europa.eu/eli/reg/2016/679/oj)). Our target is 24 hours after confirming an incident.

**Before pilot 1:** all P1 controls, the threat model, the isolation and authorization-matrix suites in CI, security.txt, and a tested break-glass procedure.

**Before pilot 2:** external penetration test with findings fixed, production partner extensions with signing and review, DPoP for devices, the long-term backup vault, and practice grants reviewed by the pen testers.

## Operations

Production runs on Azure Container Apps and zone-redundant PostgreSQL Flexible Servers in Sweden Central, behind Front Door Premium. Every piece is managed, defined in Bicep and deployed from GitHub Actions, so one person can run it.

**Compute: Container Apps, not AKS.** Microsoft points to AKS only when Kubernetes APIs are needed ([comparison](https://learn.microsoft.com/en-us/azure/container-apps/compare-options)), and we don't need them. Container Apps gives revisions with traffic splitting (canaries and instant rollback), jobs triggered manually, on a schedule or by events, KEDA scaling, and zone redundancy at no extra charge ([overview](https://learn.microsoft.com/en-us/azure/container-apps/overview), [reliability](https://learn.microsoft.com/en-us/azure/reliability/reliability-container-apps)). There are no node pools or cluster upgrades to run. Zone redundancy needs a VNet, at least 2 replicas, and must be set when the environment is created.

**Architecture (Sweden Central)**

| Component | Service | Setup |
| --- | --- | --- |
| Edge | Front Door Premium + WAF | Managed rules. Private Link to the Container Apps environment, which needs Premium |
| `kernel` | Container App | REST, MCP, token service and UI files. Min 2 replicas, 1 vCPU / 2 GiB each |
| `worker` | Container App | Outbox, async reactors, projections, cost adjustment. Min 2. Per-tenant leases via transaction-level advisory locks |
| `agents` | Container App | Agent runner. Min 1, scales on queue depth |
| `render` | Container App | Gotenberg. Scales to zero |
| Jobs | Container Apps jobs ([jobs](https://learn.microsoft.com/en-us/azure/container-apps/jobs)) | `migrate` (manual), `tenant-dump` (nightly), `invariant-check` (hourly), `restore-drill` (monthly) |
| Database | PostgreSQL Flexible Server | General Purpose, zone-redundant HA, geo-redundant backup, 35 days, private access |
| Secrets | Key Vault | Tenants' AI keys and tenant wrapping keys |
| Files | Storage (GZRS) | Evidence blobs, one container per tenant |
| Telemetry | Application Insights + Log Analytics | OpenTelemetry, traced by command ID, daily ingestion cap |

There is no message broker in release 1, because the outbox lives in Postgres. Sweden Central supports zone-redundant HA and geo-redundant backup ([regions](https://learn.microsoft.com/en-us/azure/postgresql/overview)).

**Postgres layout**

- **Placement.** One catalog database plus one database per tenant, on shared servers. A server takes at most 50 tenants, or fewer if CPU p95 stays above 60%.
- **Starting size.** D2ds\_v5 (2 vCores, 8 GiB, 844 user connections), moving to D4ds\_v5 as tenants grow. Storage starts at 128 GiB with autogrow. A server switches to read-only at 95% storage, so we alert at 80% ([limits](https://learn.microsoft.com/en-us/azure/postgresql/configure-maintain/concepts-limits)).
- **Pooling.** Built-in PgBouncer in transaction mode on port 6432 ([PgBouncer](https://learn.microsoft.com/en-us/azure/postgresql/connectivity/concepts-pgbouncer)), with `default_pool_size` 10 instead of 50, so 50 databases need at most 500 connections. `max_prepared_statements` is set above 0 for Npgsql.
- **Direct connections.** Workers that use LISTEN or session locks connect on port 5432.
- **Per-tenant metrics.** PgBouncer's per-database metrics stop at 30 databases, so we emit our own.
- **No Burstable tier.** Burstable lacks PgBouncer, HA and replicas, so we don't use it even in dev.
- **Settings fixed at creation.** Geo-redundant backup can only be chosen when a server is created, so every server gets it.

**Environments**

| Environment | Subscription | Purpose |
| --- | --- | --- |
| Local | None (a laptop with Docker) | The whole system runs with one command and no Azure account. Agents develop and test here |
| CI | GitHub runners | Ephemeral Postgres per test run |
| Dev | Non-prod | Shared. Database stopped outside working hours |
| Sandbox | Non-prod | Partner sandbox tenants with synthetic data and full execution traces. Gets each release 24 h before production |
| Production | Prod | Ring 0 is our internal tenants, ring 1 is customers |

**Local first.** `aspire run` (.NET Aspire) starts every service, PostgreSQL 17 and Gotenberg in Docker, with the Aspire dashboard for OpenTelemetry. Azure-specific code sits behind small interfaces with local implementations: blob storage (local folder or Azurite), secrets (.NET user secrets), telemetry export. The token service runs locally with dev users; Entra ID is an optional upstream. RIK, X-tee, the Business Register and EMTA have local fakes by default, with their test environments opt-in; ECB rates import from a cached sample. CI fails if a service cannot start without Azure.

Azure Policy limits regions to Sweden Central and Sweden South, and denies public database access.

**Migrations across the fleet and version skew**

1. A release ships expand-only migrations: added columns, tables and indexes.
2. The `migrate` job runs them on 4 tenant databases at a time, each in its own transaction, and records the schema version.
3. A new kernel revision takes 10% of traffic, then 100%. Version N runs on schema N−1 or N.
4. Destructive "contract" steps ship one release later.
5. If a tenant's migration fails, the rollout stops. That tenant stays on N−1 and keeps working.
6. Before a risky migration we take an on-demand backup (limit: 7 per server).

Event upcasters cover old event versions, and partner plugin suites replay before each upgrade. We don't deploy in the last 2 or first 3 business days of a month.

**Backups and point-in-time restore**

- PITR covers up to 35 days. The log backup RPO is up to 5 minutes ([backups](https://learn.microsoft.com/en-us/azure/postgresql/backup-restore/concepts-backup-restore)).
- A restore always creates a new server; restoring a single database isn't supported directly.
- **Single-tenant restore:** PITR to a temporary server, `pg_dump` that tenant's database, restore it beside the live one, switch the catalog pointer, drop the temporary server.
- **Nightly dumps** per tenant go to immutable storage in a separate subscription. They also serve tenant exit exports.
- **Long-term retention** uses Azure Backup: weekly at most, databases up to 1 TiB, restored as files.
- **Personal data erasure.** The erasure log is replayed after any restore, so restored backups don't bring back deleted keys.

**Restore drills**

| Drill | Frequency | Passes when |
| --- | --- | --- |
| Automated PITR | Monthly | Ledger checks pass, a sample trial balance matches its recorded hash, restore time is logged |
| Single-tenant restore | Quarterly | Done in under 4 h |
| Geo-restore to Sweden South | Twice a year | Server and apps run in Sweden South within the RTO |

**Disaster recovery**

| Scenario | RPO | RTO | Mechanism |
| --- | --- | --- | --- |
| Zone failure | 0 | 2 min | Zone-redundant HA fails over in 60–120 s ([reliability](https://learn.microsoft.com/en-us/azure/reliability/reliability-database-postgresql)) |
| Bad deploy | 0 | 15 min | Roll back to the previous revision |
| Tenant data corruption | Chosen point | 4 h | Single-tenant restore |
| Loss of Sweden Central | 1 h | 8 h | Geo-restore. Geo-backup lag is up to 1 h and has no PITR |
| Subscription compromise | 24 h | 24 h | Nightly dumps in the separate subscription |

Sweden South is a restricted-access region ([region pairs](https://learn.microsoft.com/en-us/azure/reliability/regions-paired)). We request access now and prove it works in the first geo-restore drill. Cross-region read replicas would bring RPO to minutes but roughly double database cost, so they are deferred.

**SLOs**

| Measure | Target |
| --- | --- |
| Availability | 99.5% per month in release 1, 99.9% from release 2 |
| Simulate one document | under 100 ms p95 |
| Commit a command | under 250 ms p95 |
| Paged view query | under 500 ms p95 |
| Outbox delivery lag | under 5 s p95 |

If the error budget is burned, feature work stops until it recovers.

**On-call and incidents (one person)**

- Support hours are 08:00–18:00 Tallinn time on weekdays. Outside those hours, only pages are answered.
- A page means one of: SLO burn rate, failed invariant check, failed backup or dump, or failed migration. Everything else goes into a daily digest.
- Incidents are posted on a status page hosted outside Azure. P1 incidents are announced to customers within 1 hour, with a post-mortem within 5 business days.
- Runbooks live in the repository. AI agents get read-only access to telemetry only.
- A contracted Azure partner is the named backup, with a sealed break-glass procedure.

**Cost drivers** (pay-as-you-go retail, EUR, Azure Retail Prices API, 5 Nov 2026)

| Driver | Price | Monthly |
| --- | --- | --- |
| Postgres D2ds\_v5 | €0.1679/h | €123; €245 with HA |
| Postgres D4ds\_v5 | €0.3357/h | €245; €490 with HA |
| Front Door Premium vs Standard | Base fee | €296 vs €31 |
| Container Apps environment (private endpoint, maintenance) | €0.0898/h | about €66 |
| Container Apps compute, about 3.5 vCPU always on | Consumption ([billing](https://learn.microsoft.com/en-us/azure/container-apps/billing)) | €150–250, estimated |
| Log Analytics ingestion | Per GB | Biggest variable cost; capped daily |

Estimated total: about €900–1,100 per month for production at pilot 1, plus €250–300 for non-production. Storage and Key Vault come on top.

## To confirm

- [ ] **Front Door Premium** at €296/month (managed WAF rules, Private Link), instead of Standard at €31. Deferred (5 Nov): nothing bought yet; decide before pilot 2's pen test.
- [x] **GitHub plan.** The free plan. Once the repository is public, Code Security and Secret Protection cost nothing; the private archive of the old repository needs neither. tools/merge-when-green.sh stays the gate.
- [ ] **Entra ID P2** for our admin accounts, if just-in-time elevation uses PIM (licensing not checked). Deferred (5 Nov): decide before production.
- [x] **99.5% SLO** with business-hours support for release 1.
- [x] **Geo-restore DR** (RPO 1 h, RTO 8 h) instead of a cross-region replica.
- [ ] **A contracted backup person** for on-call.
- [x] **Practice grants and SCIM** deferred to release 2; accountant access 12 months and auditor access 90 days by default.
- [x] **Our own token service** (OpenIddict) in front of Entra, so MCP OAuth works the same with every provider.
- [x] **Badge + PIN** for floor workers, an exception to signing in through Entra.
- [x] **Sweden South access request** for DR, and whether Container Apps is offered there (not checked).
- [ ] **To prove in a spike:** that Entra's token carries `amr`, that OpenIddict meets the MCP client ID metadata requirements, and real Container Apps compute rates (the pricing API returned zero).
